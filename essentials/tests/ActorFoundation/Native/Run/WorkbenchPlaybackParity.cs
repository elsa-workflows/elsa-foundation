using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workbench.Qualification;

// The writer/reader conformance check of #6350: the shipped profile's writer classifies journal entries in the host, and
// the history audit re-derives the same rows with the projection's own SQL. A corpus of edge entries goes through real
// owned commits on each engine; the audit must find no difference, and must find each deliberate one.
internal static partial class WorkbenchPostgresPreview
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
         {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"p","Node":"n","Parent":"f1"}]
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

    // SQLite's length() stops at a NUL, so a node that starts with one is empty there (PostgreSQL's json refuses \u0000 in
    // text, in the projection SQL as in the audit's oracle, so the entry is SQLite's only).
    private static string[] Corpus(bool postgres) => postgres ? ParityCorpus
        : [.. ParityCorpus.Select((row, index) => index != 1 ? row
            : row.TrimEnd()[..^1] + """, {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"q","Node":"\u0000n"}]""")];

    internal static async Task<int> RunPlaybackParityAsync(bool postgres)
    {
        var corpus = Corpus(postgres);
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
            : KernelDb.ForSqliteRootShipped(options);
        try
        {
            SqliteEmbeddedFoundation? sqliteHost = null;
            if (postgres)
            {
                await using (var empty = Open())
                    Require(await Kernel.Native.Run.PostgresFixtureDatabase.IsEmptyAsync(empty, token), "the parity fixture is an empty database");
                await PostgresPreviewHosting.InstallShippedAsync(options, actor.Type, protectsStarts: false, token);
            }
            else
            {
                sqliteHost = new SqliteEmbeddedFoundation(sqlite!, node, actor.Type);
                await sqliteHost.InstallShippedAsync(token);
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
                [{"NativeStructure":1,"Kind":6,"At":1000,"Frame":"incident","Node":"n","Parent":"f1","Code":"test.incident","Open":true},
                 {"NativeStructure":1,"Kind":7,"At":1001,"Frame":"warning","Node":"n","Parent":"f1","Code":"test.warning","Message":"not a playback value","Severity":"Information","Details":{"fixture":"not a playback value"}},
                 {"NativeStructure":1,"Kind":7,"At":1002,"Frame":"f1","Node":"n","Code":"test.warning","Message":"","Severity":"Warning"},
                 {"NativeStructure":1,"Kind":3,"At":1003,"Frame":"f1","Node":"n"},
                 {"NativeStructure":1,"Kind":2,"At":1003,"Frame":"after-diagnostic","Node":"after","Parent":"f1"}]
                """, 5);
            var diagnosticUpper = expected;
            await VerifyDiagnosticPlaybackAsync();
            for (var index = 0; index < corpus.Length; index++)
            {
                Require((await ingress.SendAsync(scope, new Target.Ref(probe), $"corpus-{index}", "record", corpus[index],
                    cancellationToken: token)).Outcome == AdmissionOutcome.Accepted, "the probe admits each corpus row");
                using var rows = System.Text.Json.JsonDocument.Parse(corpus[index]);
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
                await new EfStore(() => OpenPlayback(options, postgres, new SqliteAdmissionDefinitions(), qualification: null), postgres)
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
                var observations = await CountAsync(db, "FoundationJournalPlayback");
                var invalid = await CountAsync(db, "FoundationJournalPlaybackInvalid");
                var unknownScopes = await db.Database.SqlQueryRaw<long>("""
                    SELECT CAST(COUNT(*) AS bigint) AS "Value" FROM "FoundationJournalPlaybackScopes" WHERE "Known" = 0
                    """).SingleAsync(token);
                Require(observations >= 20 && invalid == malformedDiagnostics.Length + 1 && unknownScopes >= 2,
                    $"the corpus writes Playback rows, one mark per invalid row, and unknown scopes ({observations}/{invalid}/{unknownScopes})");
                var clean = await EfStore.AuditRootHistoryAsync(db, 0, long.MaxValue, token);
                Require(clean.Count == 0, "the audit re-derives exactly the writer's history: " + string.Join("; ", clean));
                Console.WriteLine($"ok the audit re-derives the writer's history of {1 + corpus.Length} corpus rows on {(postgres ? "PostgreSQL" : "SQLite")}");

                // The first corpus row's Playback rows: what the renamed copy below must produce again.
                var firstRowCandidates = await db.Database.SqlQueryRaw<long>("""
                    SELECT CAST(COUNT(*) AS bigint) AS "Value" FROM "FoundationJournalPlayback"
                    WHERE "Position" = (SELECT MIN("Position") FROM "FoundationJournalPlayback" WHERE "Activity" = 'a')
                    """).SingleAsync(token);
                Require(firstRowCandidates == 4, "the first corpus row has four first outcomes");
                await TamperAsync(db, """UPDATE "FoundationJournalPlayback" SET "Observation" = "Observation" || ' ' WHERE "Activity" = 'a'""", "playback");
                await TamperAsync(db, """DELETE FROM "FoundationJournalPlaybackScopes" WHERE "Activity" = 'w11' AND "Scope" = 'w0'""", "scopes");
                await TamperAsync(db, """DELETE FROM "FoundationJournalPlaybackInvalid" """, "invalid");
                await TamperAsync(db, """UPDATE "FoundationSequencedJournal" SET "EntryBytes" = "EntryBytes" + 1 WHERE "FirstSequence" = 1""", "range");
                await TamperAsync(db, """DELETE FROM "FoundationSequencedJournal" WHERE "Position" = (SELECT MAX("Position") FROM "Journal")""", "range");
                Console.WriteLine("ok the audit reports a changed observation, a missing scope row, a missing invalid mark, a wrong range and a missing history");

                // Inline promotion's writer (one JSON parameter per statement) on the first corpus row's edge entries, renamed,
                // as a new journal row of the probe; the revision guard is set aside inside a transaction that rolls back.
                await using (var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token))
                {
                    await db.Database.ExecuteSqlRawAsync(postgres
                        ? """ALTER TABLE "Journal" DISABLE TRIGGER kernel_require_root_journal_revision"""
                        : """DROP TRIGGER kernel_require_root_journal_revision""", token);
                    var tail = await db.Database.SqlQueryRaw<ParityTail>("""
                        SELECT s."Partition", s."Actor", (SELECT MAX(j."Position") FROM "Journal" j WHERE j."Partition" = s."Partition") AS "Position"
                        FROM "FoundationSequencedJournal" s ORDER BY s."Position" DESC LIMIT 1
                        """).SingleAsync(token);
                    var entries = corpus[0].Replace("\"Frame\":\"", "\"Frame\":\"x", StringComparison.Ordinal)
                        .Replace("\"Parent\":\"a\"", "\"Parent\":\"xa\"", StringComparison.Ordinal);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO "Journal" ("Partition", "Position", "Instance", "Revision", "Entries")
                        VALUES ({tail.Partition}, {tail.Position + 1}, {tail.Actor}, {1000L}, {entries})
                        """, token);
                    Require(await EfStore.WriteRootHistoryAsync(db, tail.Partition, tail.Position + 1, entries, token) == 1,
                        "inline promotion's writer writes the edge row's range");
                    var found = await EfStore.AuditRootHistoryAsync(db, 0, long.MaxValue, token);
                    Require(found.Count == 0 && await db.Database.SqlQueryRaw<long>($"""
                            SELECT CAST(COUNT(*) AS bigint) AS "Value" FROM "FoundationJournalPlayback" WHERE "Position" = {tail.Position + 1}
                            """).SingleAsync(token) == firstRowCandidates,
                        "the audit re-derives inline promotion's history of the edge row: " + string.Join("; ", found));
                    await transaction.RollbackAsync(token);
                }
                Console.WriteLine("ok the audit re-derives inline promotion's history of the edge entries");
            }
            if (postgres) await RefusePlaybackLayoutDriftAsync(Open, token);
            else Require(await HistoryAudit.RunAsync(postgres: false, sqlite!, []) == 0, "the history-audit command reads the SQLite file read-only");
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

        async Task TamperAsync(KernelDb db, string sql, string part)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
            Require(await db.Database.ExecuteSqlRawAsync(sql, token) > 0, $"the {part} tamper changes a row");
            var found = await EfStore.AuditRootHistoryAsync(db, 0, long.MaxValue, token);
            Require(found.Count > 0 && found.All(mismatch => mismatch.Part == part), $"the audit reports the {part} difference only: " + string.Join("; ", found));
            await transaction.RollbackAsync(token);
        }

        static Task<long> CountAsync(KernelDb db, string table) =>
            db.Database.SqlQueryRaw<long>($"""SELECT CAST(COUNT(*) AS bigint) AS "Value" FROM "{table}" """).SingleAsync();
    }

    private sealed record ParityTail(int Partition, string Actor, long Position);

    // PostgreSQL readiness still refuses a drifted layout the writer depends on (the checks the projector scenarios exercised).
    private static async Task RefusePlaybackLayoutDriftAsync(Func<KernelDb> open, CancellationToken token)
    {
        (string Drift, string Apply, string Restore)[] drifts =
        [
            ("same-name scope index with the wrong Actor collation", """
                DROP INDEX kernel_playback_scope_unknown;
                CREATE INDEX kernel_playback_scope_unknown ON "FoundationJournalPlaybackScopes"
                    ("Partition", "Actor" COLLATE pg_catalog."default", "Sequence") WHERE "Known" = 0;
                """, """
                DROP INDEX kernel_playback_scope_unknown;
                CREATE INDEX kernel_playback_scope_unknown ON "FoundationJournalPlaybackScopes" ("Partition", "Actor", "Sequence") WHERE "Known" = 0;
                """),
            ("missing cascade from raw Journal to sequenced history", """
                ALTER TABLE "FoundationSequencedJournal" DROP CONSTRAINT "FoundationSequencedJournal_Partition_Position_fkey";
                """, """
                ALTER TABLE "FoundationSequencedJournal" ADD CONSTRAINT "FoundationSequencedJournal_Partition_Position_fkey"
                    FOREIGN KEY ("Partition", "Position") REFERENCES "Journal" ("Partition", "Position") ON DELETE CASCADE;
                """),
            ("Playback parent column with the default collation", """
                ALTER TABLE "FoundationJournalPlayback" ALTER COLUMN "Parent" TYPE text COLLATE pg_catalog."default";
                """, """
                ALTER TABLE "FoundationJournalPlayback" ALTER COLUMN "Parent" TYPE text COLLATE "C";
                """),
            ("missing Playback parent column", """
                ALTER TABLE "FoundationJournalPlayback" RENAME COLUMN "Parent" TO "Ancestor";
                """, """
                ALTER TABLE "FoundationJournalPlayback" RENAME COLUMN "Ancestor" TO "Parent";
                """)
        ];
        await using var db = open();
        foreach (var (drift, apply, restore) in drifts)
        {
            await db.Database.ExecuteSqlRawAsync(apply, token);
            try
            {
                await StartOwnerAsync();
                throw new InvalidOperationException($"The owner allowed the {drift}.");
            }
            catch (StoreFormatException error) when (error.Message is "The installed playback projection is incomplete." or
                "The installed sequenced journal projection is incomplete.")
            {
                Console.WriteLine($"ok the PostgreSQL owner rejects the {drift} before starting a node ({error.Message})");
            }
            finally
            {
                // The fixture is restored even after the check's deadline.
                using var restoring = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await db.Database.ExecuteSqlRawAsync(restore, restoring.Token);
            }
        }
        await StartOwnerAsync();
        Console.WriteLine("ok the restored layout starts the PostgreSQL owner again");

        async Task StartOwnerAsync()
        {
            const string node = "playback-layout-drift";
            var actor = new PlaybackObservationProbe();
            var requests = PostgresPreviewHosting.CreateRequests(open, node, actor.Type);
            await using var owner = new PostgresPreviewHostedService(open, node, actor,
                message => throw new InvalidOperationException(message), requests: requests);
            await owner.StartAsync(token);
            await owner.StopAsync(token);
        }
    }
}
