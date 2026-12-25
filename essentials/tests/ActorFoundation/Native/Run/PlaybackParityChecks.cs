using System.Text.Json;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

// The writer classifies journal entries in the host (#6350). A corpus of edge entries goes through real commits on each
// engine, and the stored rows must equal one expected result.
internal static partial class PlaybackChecks
{
    // Each array is one record message, so one journal row. The first row (the probe's start) holds f1.
    private static readonly string[] ParityCorpus =
    [
        """
        [{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"a","Node":"n","Parent":"f1"},
         {"NativeStructure":1,"Kind":3,"At":-5,"Frame":"a","Node":"again"},
         {"NativeStructure":1,"Kind":0,"At":1},{"NativeStructure":1,"Kind":-0,"At":1},{"NativeStructure":1,"Kind":1,"At":1,"Frame":"b"},
         {"NativeStructure":1,"Kind":4,"At":253402300799999,"Frame":"é\"\\/ \u0001\t☃","Node":"ü","Parent":"a"},
         {"NativeStructure":1,"Kind":5,"At":-62135596800000,"Frame":"c","Node":"n","Parent":null},
         {"NativeStructure":1,"Kind":2,"At":0,"Frame":"e2","Node":"n","Parent":""},
         "plain", 42, [1,2], {"Other":1}, null]
        """,
        """
        [{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"d","Node":"n","Parent":"zz"},
         {"NativeStructure":1.0,"Kind":2,"At":1000,"Frame":"e","Node":"n"},
         {"NativeStructure":1,"Kind":2.0,"At":1000,"Frame":"g","Node":"n"},
         {"NativeStructure":1,"Kind":2,"At":1e3,"Frame":"g1","Node":"n"},
         {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"","Node":"n"},
         {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"h","Node":"n","Parent":7},
         {"NativeStructure":1,"Kind":7,"At":1000,"Frame":"i","Node":"n"},
         {"NativeStructure":null},
         {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"j","Node":"n","Frame":"k"},
         {"NativeStructure":1,"Kind":2,"At":12345678901234567,"Frame":"l","Node":"n"},
         {"NativeStructure":1,"Kind":"2","At":1000,"Frame":"m","Node":"n"},
         {"NativeStructure":1,"Kind":0,"At":1,"Frame":"o"},
         {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"p","Node":"n","Parent":"f1"},
         {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"q","Node":"\u0000n"},
         {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"q\u0000","Node":"n"}]
        """,
        """
        [{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"d2","Node":"n","Parent":"a"},
         {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"zz","Node":"late","Parent":"f1"},
         {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"a","Node":"repeat"},
         {"NativeStructure":1,"Kind":5,"At":1000,"Frame":"self","Node":"n","Parent":"self"}]
        """,
        "[" + string.Join(", ", Enumerable.Range(0, 12).Select(i =>
            $$"""{"NativeStructure":1,"Kind":2,"At":{{i}},"Frame":"w{{i}}","Node":"n","Parent":"{{(i == 0 ? "d2" : "w" + (i - 1))}}"}""")) + "]"
    ];

    /// <summary>A step the corpus must store: its corpus row and place in it, its parent, its observation and the scopes that hold it (none when its parents do not reach a root).</summary>
    private sealed record ExpectedStep(int Row, int Slot, string Activity, string? Parent, string Observation, params string[] Scopes);

    private static ExpectedStep Step(int row, int slot, string activity, string? parent, int kind, long at, string node, params string[] scopes) =>
        new(row, slot, activity, parent, Observation(kind, at, $"\"{activity}\"", node, parent is null ? "null" : $"\"{parent}\""), scopes);

    private static string Observation(int kind, long at, string frame, string node, string parent) =>
        $$"""{"NativeStructure":1,"Kind":{{kind}},"At":{{at}},"Frame":{{frame}},"Node":"{{node}}","Parent":{{parent}}}""";

    private const string Escaped = "é\"\\/ \u0001\t☃";

    private static readonly ExpectedStep[] ExpectedSteps =
    [
        Step(0, 0, "a", "f1", 2, 1000, "n", "a", "f1"),
        new(0, 5, Escaped, "a", Observation(4, 253402300799999, """ "é\"\\/ \u0001\t☃" """.Trim(), "ü", "\"a\""), Escaped, "a", "f1"),
        Step(0, 6, "c", null, 5, -62135596800000, "n", "c"),
        Step(0, 7, "e2", "", 2, 0, "n"),
        Step(1, 0, "d", "zz", 2, 1000, "n"),
        Step(1, 12, "p", "f1", 2, 1000, "n", "p", "f1"),
        Step(1, 13, "q", null, 2, 1000, "\\u0000n", "q"),
        Step(2, 0, "d2", "a", 2, 1000, "n", "d2", "a", "f1"),
        Step(2, 1, "zz", "f1", 2, 1000, "late", "zz", "f1"),
        Step(2, 3, "self", "self", 5, 1000, "n"),
        .. Enumerable.Range(0, 12).Select(i => Step(3, i, "w" + i, i == 0 ? "d2" : "w" + (i - 1), 2, i, "n",
            [.. Enumerable.Range(0, i + 1).Select(scope => "w" + scope), "d2", "a", "f1"]))
    ];

    internal static async Task<int> RunWriterParityAsync(bool postgres)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = deadline.Token;
        const string node = "playback-parity";
        var actor = new PlaybackObservationProbe();
        var sqlite = postgres ? null : Path.Combine(Path.GetTempPath(), $"playback-parity-{Guid.NewGuid():N}.db");
        var options = postgres
            ? new DbContextOptionsBuilder<KernelDb>().UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
                throw new InvalidOperationException("Supply an empty dedicated PostgreSQL fixture.")).Options
            : new DbContextOptionsBuilder<KernelDb>().UseSqlite(new SqliteConnectionStringBuilder
                { DataSource = sqlite, ForeignKeys = true, Pooling = false }.ConnectionString).Options;
        KernelDb Open() => postgres
            ? PostgresPreviewHosting.CreateShippedContext(options, actor.Type, protectsStarts: false)
            : KernelDb.ForRoots(options);
        try
        {
            SqliteEmbeddedFoundation? sqliteHost = null;
            if (postgres)
            {
                await using (var empty = Open())
                    Require(await PostgresFixtureDatabase.IsEmptyAsync(empty, token), "the parity fixture is an empty database");
                await ProductStore.PrepareAsync(() => PostgresPreviewHosting.CreateShippedContext(options, actor.Type, protectsStarts: false), token, Defaults.ServerPartitions);
            }
            else
            {
                sqliteHost = new SqliteEmbeddedFoundation(sqlite!, node, actor.Type);
                await sqliteHost.InstallAsync(token);
            }
            var requests = postgres ? PostgresPreviewHosting.CreateRequests(Open, node, actor.Type) : null;
            IHostedService owner = sqliteHost is null
                ? new PostgresPreviewHostedService(Open, node, actor, message => throw new InvalidOperationException(message), requests: requests)
                : sqliteHost.CreateHostedService(actor, message => throw new InvalidOperationException(message));
            await using var lifetime = (IAsyncDisposable)owner;
            var ingress = sqliteHost is null
                ? (IIngress)await PostgresPreviewHosting.OpenFoundationAsync(Open, actor.Type, requests, cancellationToken: token)
                : await sqliteHost.OpenIngressAsync(token);
            await owner.StartAsync(token);
            var scope = EmbeddedTenant.Bind("default");
            var admitted = await ingress.SendAsync(scope, new Target.Start(new Contract.StartSpec(actor.Type, "parity")), "start",
                Contract.Kinds.Start, cancellationToken: token);
            if (admitted is not { Outcome: AdmissionOutcome.Accepted, Actor: { } probe })
                throw new InvalidOperationException("The parity probe was not admitted.");
            // One message per journal row: each is sent once the previous row is in the sequenced journal.
            var expected = 1L;
            await SequencedThroughAsync(expected);
            var healthy = await ReadPlaybackAsync();
            Require(healthy is { Availability: ActorPlaybackAvailability.Available, Count: 1 },
                $"the healthy start has exactly one playable frame ({healthy?.Availability}/{healthy?.Reason}/{healthy?.Count})");
            expected = healthy!.LatestSequence;
            await RecordDiagnosticRowAsync("valid-diagnostics", """
                [{"NativeStructure":1,"Kind":6,"At":1000,"Frame":"incident","Node":"n","Parent":"f1","Code":"test\u0000incident","Open":true},
                 {"NativeStructure":1,"Kind":7,"At":1001,"Frame":"warning","Node":"n","Parent":"f1","Code":"test.warning","Message":"not a playback value","Severity":"Information","Details":{"fixture":"not a playback value"}},
                 {"NativeStructure":1,"Kind":7,"At":1002,"Frame":"f1","Node":"n","Code":"test.warning","Message":"","Severity":"Warning"},
                 {"NativeStructure":1,"Kind":3,"At":1003,"Frame":"f1","Node":"n"},
                 {"NativeStructure":1,"Kind":2,"At":1003,"Frame":"after-diagnostic","Node":"after","Parent":"f1"}]
                """, 5);
            var diagnosticUpper = expected;
            await VerifyDiagnosticPlaybackAsync();
            var rowStarts = new long[ParityCorpus.Length];
            for (var index = 0; index < ParityCorpus.Length; index++)
            {
                rowStarts[index] = expected + 1;
                Require((await ingress.SendAsync(scope, new Target.Ref(probe), $"corpus-{index}", "record", ParityCorpus[index],
                    cancellationToken: token)).Outcome == AdmissionOutcome.Accepted, "the probe admits each corpus row");
                using var rows = System.Text.Json.JsonDocument.Parse(ParityCorpus[index]);
                await SequencedThroughAsync(expected += rows.RootElement.GetArrayLength());
            }
            string[] malformedDiagnostics =
            [
                """[{"NativeStructure":1,"Kind":6,"At":1003,"Frame":"f1","Node":"n","Code":""}]""",
                """[{"NativeStructure":1,"Kind":7,"At":1003,"Frame":"f1","Node":"n","Code":"test.warning","Message":"m","Severity":"Error"}]""",
                """[{"NativeStructure":1,"Kind":7,"At":1003,"Frame":"f1","Node":"n","Code":"test.warning","Message":"m","Severity":"Warning","Details":{"bad":42}}]""",
                """[{"NativeStructure":1,"Kind":7,"At":1003,"Frame":"f1","Node":"n","Code":"test.warning","Code":"other","Message":"m","Severity":"Warning"}]""",
                """[{"NativeStructure":1,"Kind":8,"At":1003,"Frame":"f1","Node":"n","Code":"test.future"}]"""
            ];
            for (var index = 0; index < malformedDiagnostics.Length; index++)
                await RecordDiagnosticRowAsync($"malformed-diagnostic-{index}", malformedDiagnostics[index], 1);
            await owner.StopAsync(token);
            await VerifyDiagnosticPlaybackAsync();
            Require(await ReadPlaybackAsync(expected) is
                { Availability: ActorPlaybackAvailability.Unavailable, Reason: "occurrence-observation-unknown", Items.Count: 0 },
                "a reopened reader still refuses malformed and unsupported observations above the frozen prefix");

            async Task<ActorPlaybackPage?> ReadPlaybackAsync(long? upper = null) =>
                await new EfStore(Open, postgres)
                    .ReadRootPlaybackAsync(scope.Tenant, probe.Id, new(100, null, null, null, upper), token);

            async Task VerifyDiagnosticPlaybackAsync()
            {
                var page = await ReadPlaybackAsync(diagnosticUpper);
                Require(page is { Availability: ActorPlaybackAvailability.Available, Count: 2, Items.Count: 2 } &&
                    page.Items[0].Observation == healthy.Items[0].Observation && page.Items[0].NextActivity == "after-diagnostic",
                    "valid incidents and warnings leave the original and subsequent steps playable without diagnostic content");
            }

            async Task RecordDiagnosticRowAsync(string id, string payload, int count)
            {
                Require((await ingress.SendAsync(scope, new Target.Ref(probe), id, "record", payload, cancellationToken: token)).Outcome ==
                    AdmissionOutcome.Accepted, "the probe admits the diagnostic journal row");
                await SequencedThroughAsync(expected += count);
            }

            await using (var db = Open())
            {
                var stored = await StepsAsync(db);
                Require(stored[0].Activity == "f1" && stored[1].Activity == "after-diagnostic" &&
                    stored.Select((step, index) => step.Ordinal == index).All(numbered => numbered),
                    "the start and the diagnostic row store one step each, and the steps are numbered without a gap");
                RequireSteps(stored[2..], ExpectedSteps, step => rowStarts[step.Row], "the corpus");
                var invalid = await db.Database.SqlQueryRaw<long>("""
                    SELECT "Sequence" AS "Value" FROM "elsa_engine_playback_gap" ORDER BY "Sequence"
                    """).ToArrayAsync(token);
                Require(await db.Database.SqlQueryRaw<int>("""
                    SELECT CAST(COUNT(*) AS integer) AS "Value" FROM "FoundationSequencedJournal" s
                    JOIN "elsa_engine_journal" j ON j."Partition" = s."Partition" AND j."Position" = s."Position"
                    WHERE s."EntryBytes" <> octet_length(j."Entries")
                    """).SingleAsync(token) == 0, "each journal row records the size of its entries");
                Require(invalid.Length == malformedDiagnostics.Length + 1 && invalid[0] == rowStarts[1] + 1,
                    "each row with an invalid entry has one mark, at its first invalid entry");
                Console.WriteLine($"ok the writer stores the expected steps, scopes and marks of {ParityCorpus.Length} corpus rows");

                // Inline promotion's writer (one JSON parameter per statement) on the first corpus row's edge entries, renamed,
                // as a new journal row of the probe, inside a transaction that rolls back.
                await using (var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token))
                {
                    var tail = await db.Database.SqlQueryRaw<ParityTail>("""
                        SELECT s."Partition", s."Actor", (SELECT MAX(j."Position") FROM "elsa_engine_journal" j WHERE j."Partition" = s."Partition") AS "Position"
                        FROM "FoundationSequencedJournal" s ORDER BY s."Position" DESC LIMIT 1
                        """).SingleAsync(token);
                    var entries = ParityCorpus[0].Replace("\"Frame\":\"", "\"Frame\":\"x", StringComparison.Ordinal)
                        .Replace("\"Parent\":\"a\"", "\"Parent\":\"xa\"", StringComparison.Ordinal);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO "elsa_engine_journal" ("Partition", "Position", "Actor", "Revision", "Entries")
                        VALUES ({tail.Partition}, {tail.Position + 1}, {tail.Actor}, {1000L}, {entries})
                        """, token);
                    Require(await EfStore.WriteRootHistoryAsync(db, tail.Partition, tail.Position + 1, entries, token) == 1,
                        "inline promotion's writer writes the edge row's range");
                    var renamed = ExpectedSteps.Where(step => step.Row == 0).Select(step => step with
                    {
                        Activity = "x" + step.Activity,
                        Parent = step.Parent == "a" ? "xa" : step.Parent,
                        Observation = step.Observation.Replace("\"Frame\":\"", "\"Frame\":\"x", StringComparison.Ordinal)
                            .Replace("\"Parent\":\"a\"", "\"Parent\":\"xa\"", StringComparison.Ordinal),
                        Scopes = [.. step.Scopes.Select(scope => scope == "f1" ? scope : "x" + scope)]
                    }).ToArray();
                    RequireSteps((await StepsAsync(db))[stored.Length..], renamed, _ => expected + 1, "inline promotion's edge row");
                    await transaction.RollbackAsync(token);
                }
                Console.WriteLine("ok inline promotion's writer stores the same steps for the edge entries");
            }
            return 0;
        }
        finally
        {
            if (sqlite is not null)
                foreach (var file in new[] { sqlite, sqlite + "-wal", sqlite + "-shm" }) File.Delete(file);
        }

        async Task SequencedThroughAsync(long sequence)
        {
            await using var db = Open();
            while (await db.Database.SqlQueryRaw<long>("""
                SELECT CAST(COALESCE(MAX("LastSequence"), 0) AS bigint) AS "Value" FROM "FoundationSequencedJournal"
                """).SingleAsync(token) < sequence)
                await Task.Delay(25, token);
        }

        async Task<StoredStep[]> StepsAsync(KernelDb db)
        {
            var steps = await db.Database.SqlQueryRaw<StoredStep>("""
                SELECT "Activity", "Ordinal", "Sequence", "CommitOrdinal", "Parent", "Observation" FROM "elsa_engine_playback_activity" ORDER BY "Ordinal"
                """).ToArrayAsync(token);
            var scopes = await db.Database.SqlQueryRaw<StoredScope>("""
                SELECT "Activity", "Scope", "Ordinal", "Sequence", "Known" FROM "elsa_engine_playback_scope"
                """).ToArrayAsync(token);
            Require(scopes.Where(member => member.Known == 1).GroupBy(member => member.Scope).All(scope =>
                    scope.OrderBy(member => member.Sequence).Select((member, index) => member.Ordinal == index).All(numbered => numbered)),
                "each scope numbers its steps in sequence order without a gap");
            foreach (var step in steps) step.Scopes = [.. scopes.Where(scope => scope.Activity == step.Activity)];
            Require(steps.All(step => step.Scopes.All(scope => scope.Sequence == step.Sequence)), "each scope row carries its step's sequence");
            return steps;
        }

        static void RequireSteps(StoredStep[] stored, ExpectedStep[] expected, Func<ExpectedStep, long> rowStart, string label)
        {
            Require(stored.Select(step => step.Activity).SequenceEqual(expected.Select(step => step.Activity)),
                $"{label} stores the first valid outcome of each activity ({string.Join(", ", stored.Select(step => step.Activity))})");
            foreach (var (step, wanted) in stored.Zip(expected))
            {
                Require(step.Sequence == rowStart(wanted) + wanted.Slot && step.CommitOrdinal == wanted.Slot && step.Parent == wanted.Parent,
                    $"{label} places {wanted.Activity} at its entry");
                // The journal's own escapes are kept, so the text can differ.
                using var observation = JsonDocument.Parse(step.Observation);
                using var expectedObservation = JsonDocument.Parse(wanted.Observation);
                Require(JsonElement.DeepEquals(observation.RootElement, expectedObservation.RootElement), $"{label} keeps the observation of {wanted.Activity} ({step.Observation})");
                var known = wanted.Scopes.Length != 0;
                Require(step.Scopes.All(scope => scope.Known == (known ? 1 : 0)) && step.Scopes.Select(scope => scope.Scope).Order(StringComparer.Ordinal)
                        .SequenceEqual((known ? wanted.Scopes : [wanted.Activity]).Order(StringComparer.Ordinal)),
                    $"{label} stores the scopes of {wanted.Activity}");
            }
        }
    }

    private sealed class StoredStep
    {
        public string Activity { get; init; } = "";
        public long Ordinal { get; init; }
        public long Sequence { get; init; }
        public int CommitOrdinal { get; init; }
        public string? Parent { get; init; }
        public string Observation { get; init; } = "";
        [System.ComponentModel.DataAnnotations.Schema.NotMapped] public StoredScope[] Scopes { get; set; } = [];
    }

    private sealed record StoredScope(string Activity, string Scope, long Ordinal, long Sequence, int Known);

    private sealed record ParityTail(int Partition, string Actor, long Position);
}
