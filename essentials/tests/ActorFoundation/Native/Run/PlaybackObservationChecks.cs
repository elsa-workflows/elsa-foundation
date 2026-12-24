using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Hosting;
using Contract = Kernel.Foundation.Contracts;
using ContractKinds = Kernel.Foundation.Contracts.Kinds;

namespace Kernel.Native.Run;

internal static partial class PlaybackChecks
{
    /// <summary>Checks what the playback index keeps, refuses and drops for journal observations an actor recorded.</summary>
    internal static async Task<int> RunAsync(bool postgres)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        const string node = "playback-observation-probe";
        var actor = new PlaybackObservationProbe();
        var folder = Directory.CreateTempSubdirectory("playback-observations-");
        try
        {
            await CheckAsync();
            return 0;
        }
        finally { folder.Delete(recursive: true); }

        async Task CheckAsync()
        {
        var sqlite = postgres ? null : Path.Combine(folder.FullName, "kernel.db");
        var options = postgres
            ? new DbContextOptionsBuilder<KernelDb>().UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
                throw new InvalidOperationException("Supply an empty dedicated PostgreSQL fixture.")).Options
            : new DbContextOptionsBuilder<KernelDb>().UseSqlite(new SqliteConnectionStringBuilder
                { DataSource = sqlite, ForeignKeys = true, Pooling = false }.ConnectionString).Options;
        var definitions = new SqliteAdmissionDefinitions();
        KernelDb OpenWith(DbContextOptions<KernelDb> with) => postgres
            ? PostgresPreviewHosting.CreateShippedContext(with, actor.Type, protectsStarts: false)
            : KernelDb.ForSqliteRootRuntime(with, definitions);
        KernelDb Open() => OpenWith(options);
        var reads = new EfStore(Open, postgres);
        var query = new ActorPlaybackQuery(2, 0, null, null);
        var sqliteHost = sqlite is null ? null : new SqliteEmbeddedFoundation(sqlite, node, actor.Type);
        if (sqliteHost is not null) await sqliteHost.InstallAsync(token);
        else await ProductStore.PrepareAsync(Open, token);
        var requests = postgres ? PostgresPreviewHosting.CreateRequests(Open, node, actor.Type) : null;
        IHostedService owner = sqliteHost is null
            ? new PostgresPreviewHostedService(Open, node, actor, Escalate, requests: requests)
            : sqliteHost.CreateHostedService(actor, Escalate);
        await using var lifetime = (IAsyncDisposable)owner;
        var ingress = sqliteHost is null
            ? (IIngress)await PostgresPreviewHosting.OpenFoundationAsync(Open, actor.Type, requests, cancellationToken: token)
            : await sqliteHost.OpenIngressAsync(token);
        await owner.StartAsync(token);
        var scope = EmbeddedTenant.Bind("default");
        var admitted = await ingress.SendAsync(scope, new Target.Start(new Contract.StartSpec(actor.Type, "playback")), "start",
            Contract.Kinds.Start, cancellationToken: token);
        if (admitted is not { Outcome: AdmissionOutcome.Accepted, Actor: { } exact })
            throw new InvalidOperationException("The malformed-observation probe was not admitted.");

        var initial = await ObserveAfterAsync(0);
        var children = await SendAsync("children", """
            [{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f2","Node":"child","Parent":"f1"},
             {"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f3","Node":"grandchild","Parent":"f2"}]
            """, initial.LatestSequence);
        var prefix = await SendAsync("diagnostics",
            """["b:f900:unmarked","{\"NativeStructure\":1,\"Kind\":2,\"At\":1,\"Frame\":\"f900\",\"Node\":\"lookalike\"}"]""",
            children.LatestSequence);
        Require(initial is { Availability: ActorPlaybackAvailability.Available, Count: 1 } &&
            children is { Availability: ActorPlaybackAvailability.Available, Count: 3 } &&
            prefix is { Availability: ActorPlaybackAvailability.Available, Count: 3 },
            "unmarked diagnostic strings leave Playback membership unchanged");
        var observer = new PlaybackScopePlanObserver(postgres);
        var monitored = new EfStore(() => OpenWith(new DbContextOptionsBuilder<KernelDb>(options).AddInterceptors(observer).Options), postgres);
        var ranked = await monitored.ReadRootPlaybackAsync(scope.Tenant, exact.Id,
            new(2, 2, null, "f1", prefix.UpperSequence, prefix.RetainedAfterSequence) { IncludeDescendants = true }, token);
        Require(ranked is { Availability: ActorPlaybackAvailability.Available, SelectedPosition: 2 } &&
            ranked.Items.Any(item => item.Position == 2) && observer.Checked == 3,
            "the bounded scoped queries seek a nonzero frozen rank");
        var clean = prefix;
        var scopedQuery = new ActorPlaybackQuery(2, null, null, "f1") { IncludeDescendants = true };
        var original = await ReadScopeAsync(scopedQuery);
        var orphan = await SendAsync("orphan", """
            [{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f9","Node":"orphan","Parent":"f10"}]
            """, prefix.LatestSequence);
        clean = await SendAsync("late-parent", """
            [{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f10","Node":"late-parent","Parent":"f1"}]
            """, orphan.LatestSequence);
        var unavailable = await ReadScopeAsync(scopedQuery);
        var frozenScope = await ReadScopeAsync(scopedQuery with
        {
            UpperSequence = original!.UpperSequence,
            RetainedAfterSequence = original.RetainedAfterSequence
        });
        var exactOrphan = await ReadScopeAsync(scopedQuery with { Activity = "f9", IncludeDescendants = false });
        Require(original is { Availability: ActorPlaybackAvailability.Available } && original.Count == prefix.Count &&
            frozenScope is { Availability: ActorPlaybackAvailability.Available } && frozenScope.Count == prefix.Count &&
            clean is { Availability: ActorPlaybackAvailability.Available } && clean.Count == prefix.Count + 2 &&
            exactOrphan is { Availability: ActorPlaybackAvailability.Available, Count: 1 } &&
            unavailable is { Availability: ActorPlaybackAvailability.Unavailable, Reason: "scope-ancestry-unknown", Items.Count: 0 },
            "a late parent never repairs the orphan's committed ancestry or disturbs earlier frozen, exact and global membership");

        Task<ActorPlaybackPage?> ReadScopeAsync(ActorPlaybackQuery scopeQuery) =>
            reads.ReadRootPlaybackAsync(scope.Tenant, exact.Id, scopeQuery, token);

        string[] malformed =
        [
            """{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f900","Node":["bad"]}""",
            """{"NativeStructure":1,"Kind":2,"At":1e3,"Frame":"f901","Node":"bad"}""",
            """{"NativeStructure":1,"Kind":2,"At":253402300800000,"Frame":"f902","Node":"bad"}""",
            """{"NativeStructure":2,"Kind":2,"At":1000,"Frame":"f903","Node":"bad"}""",
            """{"NativeStructure":1,"NativeStructure":2,"Kind":2,"At":1000,"Frame":"f904","Node":"bad"}"""
        ];
        var stale = clean;
        for (var index = 0; index < malformed.Length; index++)
            stale = await SendAsync($"marked-{index}", "[" + malformed[index] + "]", stale.LatestSequence);

        await using var write = Open();
        var invalid = await write.Database.SqlQuery<long>($"""
            SELECT CAST(COUNT(*) AS bigint) AS "Value" FROM "FoundationJournalPlaybackInvalid" invalid
            JOIN "FoundationRootBirths" birth ON birth."Partition" = invalid."Partition" AND birth."Actor" = invalid."Actor"
            WHERE birth."Tenant" = {scope.Tenant} AND birth."Reference" = {exact.Id} AND birth."Creation" = 1
            """).SingleAsync(token);
        Require(invalid == malformed.Length, "every malformed marked observation gets a retained refusal receipt");
        var frozen = await reads.ReadRootPlaybackAsync(scope.Tenant, exact.Id,
            query with { UpperSequence = clean.UpperSequence, RetainedAfterSequence = clean.RetainedAfterSequence }, token);
        Require(stale is { Availability: ActorPlaybackAvailability.Unavailable, Reason: "occurrence-observation-unknown", Items.Count: 0 } &&
            frozen is { Availability: ActorPlaybackAvailability.Available } && frozen.Count == clean.Count && frozen.LatestSequence > frozen.UpperSequence,
            "malformed marked observations refuse fresh admission while earlier frozen membership remains playable");
        await SendAsync("finish", "[]", 0, PlaybackObservationProbe.Finish);
        await RetireAsync();
        ActorRef? kept = postgres ? await StartKeptAsync() : null;
        await owner.StopAsync(token);
        if (kept is { } run) await RefuseNamespaceReplacementAsync(run);

        async Task<ActorRef> StartKeptAsync()
        {
            var started = await ingress.SendAsync(scope, new Target.Start(new Contract.StartSpec(actor.Type, "kept")), "start-kept",
                Contract.Kinds.Start, cancellationToken: token);
            while (await reads.ReadRootPlaybackAsync(scope.Tenant, started.Actor!.Value.Id, query, token) is not { LatestSequence: > 0 })
                await Task.Delay(25, token);
            return started.Actor.Value;
        }

        // Runs after the owner stopped, so that only the read sees the replaced schema.
        async Task RefuseNamespaceReplacementAsync(ActorRef root)
        {
            await write.Database.ExecuteSqlRawAsync("""
                CREATE SCHEMA playback_replacement;
                CREATE TABLE playback_replacement."KernelStoreVersions" AS TABLE public."KernelStoreVersions";
                CREATE TABLE playback_replacement."FoundationJournalPlayback" AS TABLE public."FoundationJournalPlayback";
                """, token);
            var swap = new PlaybackNamespaceSwap(ct => write.Database.ExecuteSqlRawAsync("""
                ALTER SCHEMA public RENAME TO playback_departed;
                ALTER SCHEMA playback_replacement RENAME TO public;
                """, ct));
            var swapped = new EfStore(() => OpenWith(new DbContextOptionsBuilder<KernelDb>(options).AddInterceptors(swap).Options), postgres);
            var refused = false;
            try
            {
                await swapped.ReadRootPlaybackAsync(scope.Tenant, root.Id, new(2, null, "f1", "f1"), token);
            }
            catch (StoreFormatException error) when (error.Message == "The playback read changed its physical source.")
            {
                refused = swap.Completed;
            }
            Require(refused, "a namespace replaced after the read pinned its tables is refused by the anchor statement");
        }

        async Task RetireAsync()
        {
            Contract.IActorReads actors = sqliteHost is null ? (Contract.IActorReads)ingress : sqliteHost.CreateReads();
            ActorView? ended;
            while ((ended = await actors.GetAsync(scope, exact, token)) is not { Header.Status: ActorStatus.Finished }) await Task.Delay(25, token);
            var key = await write.Database.SqlQuery<PlaybackActorKey>($"""
                SELECT "Partition", "Actor" FROM "FoundationRootBirths"
                WHERE "Tenant" = {scope.Tenant} AND "Reference" = {exact.Id} AND "Creation" = 1
                """).SingleAsync(token);
            Require(await ScopesAsync() > 0, "the run has committed descendant membership before Delete");
            var admitted = postgres
                ? await new PostgresRootAdmission(Open, TimeSpan.FromHours(1)).AdmitRootOperatorAsync(scope.Tenant, exact.Id, "playback-delete",
                    ContractKinds.Delete, null, null, token, ended.Selection) is not null
                : (await new SqliteRootAdmission(Open, TimeSpan.FromHours(1), definitions).OperateAsync(scope.Tenant, exact, "playback-delete",
                    ContractKinds.Delete, ended.Selection!, null, null, token)).Outcome == AdmissionOutcome.Accepted;
            Require(admitted, "the selected Delete is admitted");
            while (await actors.GetAsync(scope, exact, token) is not null) await Task.Delay(25, token);
            Require(await ScopesAsync() == 0, "retirement removes the run's Playback scope index");

            Task<long> ScopesAsync() => write.Database.SqlQuery<long>($"""
                SELECT CAST(COUNT(*) AS bigint) AS "Value" FROM "FoundationJournalPlaybackScopes"
                WHERE "Partition" = {key.Partition} AND "Actor" = {key.Actor}
                """).SingleAsync(token);
        }

        async Task<ActorPlaybackPage> SendAsync(string id, string payload, long after, string kind = "record")
        {
            var delivery = await ingress.SendAsync(scope, new Target.Ref(exact), id, kind, payload, cancellationToken: token);
            Require(delivery.Outcome == AdmissionOutcome.Accepted, "the owned probe admits the journal observation");
            return await ObserveAfterAsync(after);
        }

        async Task<ActorPlaybackPage> ObserveAfterAsync(long after)
        {
            while (true)
            {
                var page = await reads.ReadRootPlaybackAsync(scope.Tenant, exact.Id, query, token);
                if (page is not null && page.LatestSequence > after) return page;
                await Task.Delay(25, token);
            }
        }

        static void Escalate(string message) => throw new InvalidOperationException(message);
        }
    }

    private sealed class PlaybackScopePlanObserver(bool postgres) : DbCommandInterceptor
    {
        internal int Checked { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            (string Name, string SqliteKey) expected = command.CommandText switch
            {
                var sql when sql.Contains("/* playback scoped rank */", StringComparison.Ordinal) =>
                    ("kernel_playback_scope_rank", "Ordinal>? AND Ordinal<?"),
                var sql when sql.Contains("/* playback scoped retained bound */", StringComparison.Ordinal) =>
                    ("kernel_playback_scope_sequence", "Sequence>? AND Sequence<?"),
                var sql when sql.Contains("/* playback scoped ancestry */", StringComparison.Ordinal) =>
                    ("kernel_playback_scope_unknown", "kernel_playback_scope_unknown"),
                _ => default
            };
            if (expected.Name is null) return result;

            await using var explain = command.Connection!.CreateCommand();
            explain.Transaction = command.Transaction;
            explain.CommandText = (postgres ? "EXPLAIN (COSTS OFF) " : "EXPLAIN QUERY PLAN ") + command.CommandText;
            foreach (DbParameter parameter in command.Parameters)
            {
                var copy = explain.CreateParameter();
                copy.ParameterName = parameter.ParameterName;
                copy.Value = parameter.Value;
                copy.DbType = parameter.DbType;
                explain.Parameters.Add(copy);
            }

            var plan = new List<string>();
            await using var reader = await explain.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                plan.Add(reader.GetString(postgres ? 0 : 3));
            var index = postgres ? expected.Name : expected.SqliteKey;
            Require(plan.Any(line => line.Contains(index, StringComparison.Ordinal)) &&
                !plan.Any(line => line.Contains(postgres ? "Seq Scan" : "TEMP B-TREE", StringComparison.Ordinal)),
                $"the actual scoped query uses {expected.Name} for an ordered range ({string.Join(" | ", plan)})");
            if (expected.Name == "kernel_playback_scope_rank")
            {
                Require(plan.Any(line => postgres
                        ? line.Contains("Index Cond:", StringComparison.Ordinal) &&
                          (line.Contains("\"Sequence\" = member.\"Sequence\"", StringComparison.Ordinal) ||
                           line.Contains("\"Activity\" = member.\"Activity\"", StringComparison.Ordinal))
                        : line.Contains("SEARCH p USING INDEX", StringComparison.Ordinal) &&
                          (line.Contains("Sequence=?", StringComparison.Ordinal) || line.Contains("Activity=?", StringComparison.Ordinal))),
                    "the bounded rank joins each scoped member to one exact observation");
            }
            Checked++;
            return result;
        }
    }

    private sealed class PlaybackNamespaceSwap(Func<CancellationToken, Task> replace) : DbCommandInterceptor
    {
        internal bool Completed { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Completed || !command.CommandText.Contains("/* playback exact anchor */", StringComparison.Ordinal)) return result;
            await replace(cancellationToken);
            Completed = true;
            return result;
        }
    }

    private sealed record PlaybackActorKey(int Partition, string Actor);

    internal sealed class PlaybackObservationProbe : Contract.IActorType
    {
        internal const string Finish = "finish";
        public string Type => "playback-observation-probe";
        public bool Withholds(ActorHeader header) => false;
        public long TerminalGrowth(ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorHeader header, string state, long now) => false;
        public RestorePlan RestoreWaits(ActorHeader header, string state) => new([], [], []);
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken)
        {
            if (turn.StartSettings is not null)
            {
                turn.State = "ready";
                turn.Record(new { NativeStructure = 1, Kind = 2, At = turn.Now, Frame = "f1", Node = "probe" });
            }
            foreach (var message in turn.Inbox.Where(message => message.Kind == "record"))
            {
                using var observations = JsonDocument.Parse(message.Payload!);
                foreach (var observation in observations.RootElement.EnumerateArray()) turn.Record(observation);
            }
            if (turn.Inbox.Any(message => message.Kind == Finish)) turn.End(ActorStatus.Finished);
            return ValueTask.CompletedTask;
        }
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine($"ok {message}");
    }
}
