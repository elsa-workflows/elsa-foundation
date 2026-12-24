using System.Collections.Concurrent;
using System.Diagnostics;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Kernel.Runtime.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

internal static class MigratedWorkerPairChecks
{
    private const string Kind = "migrated-worker-pair-fixture";
    private const string Request = "migrated-worker-pair";
    private const string Tenant = "default";

    internal static async Task<int> RunAsync(string provider, string fence)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var folder = Directory.CreateTempSubdirectory(Kind);
        try
        {
            var path = Path.Combine(folder.FullName, "pair.db");
            var (reference, receipts) = await RunOwnerAsync(provider, fence, path, replay: null, budget.Token);
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
            foreach (var argument in new[] { typeof(MigratedWorkerPairChecks).Assembly.Location,
                         "migrated-worker-pair-replay", provider, fence, path, reference.Id })
                start.ArgumentList.Add(argument);
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the cold pair owner.");
            try
            {
                await child.WaitForExitAsync(budget.Token);
                Check(child.ExitCode == 0, "the fresh process reopened the same completed pair without callbacks");
            }
            finally
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync();
            }
            await using var db = OpenStore(provider, path)();
            var replayed = await ReadAssignmentsAsync(db, budget.Token);
            Check(receipts.Select(ReceiptSnapshot).SequenceEqual(replayed.Select(ReceiptSnapshot)),
                "cold replay preserves both exact receipt rows");
            return 0;
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static async Task<int> ReplayAsync(string provider, string fence, string path, string reference)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await RunOwnerAsync(provider, fence, path, new Contract.ActorRef(reference), budget.Token);
        return 0;
    }

    private static Func<KernelDb> OpenStore(string provider, string path)
    {
        var options = new DbContextOptionsBuilder<KernelDb>();
        var host = new RootPublicEventHost(Kind, true);
        if (provider == "postgres")
        {
            options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
                throw new InvalidOperationException("Set KERNEL_PREVIEW_POSTGRES to a fresh database."));
            return () => KernelDb.ForPostgresRootShipped(options.Options, host, Tenant);
        }
        options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString());
        var definitions = new SqliteAdmissionDefinitions();
        return () => KernelDb.ForSqliteRootRuntime(options.Options, definitions, publicEventHost: host, workerTenant: Tenant);
    }

    private static async Task<(Contract.ActorRef Reference, AssignmentRow[] Receipts)> RunOwnerAsync(
        string provider, string fence, string path, Contract.ActorRef? replay, CancellationToken token)
    {
        var open = OpenStore(provider, path);
        await using var db = open();
        var postgres = provider == "postgres";
        if (replay is null)
        {
            if (postgres)
            {
                Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "the pair uses a fresh PostgreSQL database");
                await PreparePostgresWithIndexChecksAsync(open, db, token);
            }
            else await ProductStore.InstallSqliteAsync(path, Kind, protectsStarts: true, token);
        }

        var inBatch = fence == "in-batch";
        var scope = Elsa.ActorFoundation.TestSupport.ContractScopes.Bind(Tenant);
        var node = replay is null ? "pair-first" : "pair-cold";
        var actor = new PairActor(replay is not null);
        var errors = new ConcurrentQueue<Exception>();
        var pickup = new QualifiedWorkerPickup(scope.Tenant, (dispatch, _) => ValueTask.FromResult(
            dispatch.Queued.Job.Tenant == scope.Tenant && dispatch.Queued.Job.Key is "a" or "b" &&
            dispatch.Model == Kind && dispatch.Executable == Kind && dispatch.Binding.TypeData == "pair"));
        var remote = postgres ? PostgresPreviewHosting.CreateRequestsWithRootStartProtection(open, node, Kind, Protect) : null;
        var local = postgres ? null : SqliteEmbeddedHosting.CreateRequests(path, node, Kind, protectRootStart: Protect);
        var starts = postgres ? remote!.BindProtectedRootStarts(scope) : local!.BindProtectedRootStarts(scope);

        await using var owner = postgres
            ? await PostgresPreviewHosting.StartAsync(open, node, actor, Fail, null, token, errors.Enqueue, remote!,
                fenceInBatch: inBatch, workerPickup: pickup)
            : await SqliteEmbeddedHosting.StartFoundationAsync(path, node, actor, Fail, fenceInBatch: inBatch,
                cancellationToken: token, onFault: errors.Enqueue, requests: local!, workerPickup: pickup);
        try
        {
            while (!await db.Partitions.AnyAsync(partition => partition.Owner == node, token)) await Task.Delay(20, token);
            var reads = postgres
                ? (Contract.IActorReads)await PostgresPreviewHosting.OpenFoundationAsync(open, Kind, remote!, cancellationToken: token)
                : SqliteEmbeddedHosting.CreateFoundationReads(path);
            var start = new Contract.StartSpec(Kind, "pair", Labels: new Dictionary<string, string> { ["executable"] = Kind });
            var admission = await starts.StartAsync(Request, start, token);
            var expected = replay is null ? Contract.AdmissionOutcome.Accepted : Contract.AdmissionOutcome.Duplicate;
            Check(admission.Outcome == expected && admission.Actor is not null &&
                (replay is null || replay == admission.Actor), $"protected start returns {expected} for the original actor");
            var reference = admission.Actor!.Value;

            if (replay is null)
            {
                while ((await reads.GetAsync(scope, reference, token))?.Header.Labels.ContainsKey("applied-b") != true)
                    await Task.Delay(20, token);
                var held = await ReadAssignmentsAsync(db, token);
                Check(held is [{ Slot: not null, EnteredAt: not null, ReceiptUntil: null, ReceiptResult: null, Pending: false } a,
                        { Slot: null, ReceiptUntil: not null, ReceiptResult.Length: 32, Pending: false } b] &&
                    a.Attempt == await actor.EnteredA.Task.WaitAsync(token) && b.Attempt == await actor.EnteredB.Task.WaitAsync(token),
                    "B committed while A still holds its first slot and has no staged body");
                actor.Release.TrySetResult();
            }

            while ((await reads.GetAsync(scope, reference, token))?.Header is not { Status: Contract.ActorStatus.Finished } header ||
                !header.Labels.ContainsKey("applied-a") || !header.Labels.ContainsKey("applied-b"))
                await Task.Delay(20, token);
            var receipts = await ReadAssignmentsAsync(db, token);
            Check(receipts.Select(row => DurableKeyJson.Read<string>(row.JobKey)).SequenceEqual(["a", "b"]) &&
                receipts.All(row => row is { AttemptNumber: 1, Slot: null, EnteredAt: not null,
                    ReceiptUntil: not null, ReceiptResult.Length: 32, Pending: false }),
                "both first attempts applied exactly once and released their slots");
            await owner.StopAsync(token);
            Check(actor.Entries == (replay is null ? 2 : 0) && errors.IsEmpty, "the owner observed the exact callback count without errors");
            return (reference, receipts);
        }
        finally { actor.Release.TrySetResult(); }
    }

    private static async Task PreparePostgresWithIndexChecksAsync(Func<KernelDb> open, KernelDb db, CancellationToken token)
    {
        var connection = db.Database.GetConnectionString()!;
        await ActorFoundationMigrations.ApplyPostgreSqlAsync(connection, new() { Policy = EfMigratePolicy.AutoMigrate }, token);
        var indexDefinition = await db.Database.SqlQueryRaw<string>("""
            SELECT pg_get_indexdef(to_regclass('"IX_FoundationWorkerAssignments_ReceiptDue"')) AS "Value"
            """).SingleAsync(token);
        const string drop = """DROP INDEX "IX_FoundationWorkerAssignments_ReceiptDue" """;

        await db.Database.ExecuteSqlRawAsync(drop, token);
        try
        {
            await ActorFoundationMigrations.ApplyPostgreSqlAsync(connection, new() { Policy = EfMigratePolicy.Validate }, token);
            Check(true, "the damaged database still has the current migration history");
            var refused = await RefusesMissingIndexAsync(() => EfStore.PrepareMigratedStoreAsync(db, 1, token));
            var seeds = await db.Database.SqlQueryRaw<string>("""
                SELECT concat_ws('/', (SELECT count(*) FROM "Partitions"), (SELECT count(*) FROM "Projections"),
                    (SELECT count(*) FROM "FoundationRootIssuer")) AS "Value"
                """).SingleAsync(token);
            Check(seeds == "0/0/0", $"preparation left partitions/projections/issuer at {seeds}");
            Check(refused, "preparation refused the missing receipt index");
        }
        finally { await db.Database.ExecuteSqlRawAsync(indexDefinition, token); }

        await EfStore.PrepareMigratedStoreAsync(db, 1, token);
        await db.Database.ExecuteSqlRawAsync(drop, token);
        try
        {
            Check(await RefusesMissingIndexAsync(() => PostgresPreviewHosting.OpenFoundationAsync(open, Kind, cancellationToken: token)),
                "opening still refuses a receipt index dropped after preparation");
        }
        finally { await db.Database.ExecuteSqlRawAsync(indexDefinition, token); }

        static async Task<bool> RefusesMissingIndexAsync(Func<Task> operation)
        {
            try { await operation(); }
            catch (StoreFormatException error) when (error.Message == "The receipt expiry index differs from this build.") { return true; }
            return false;
        }
    }

    private static Task<AssignmentRow[]> ReadAssignmentsAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQuery<AssignmentRow>($"""
            SELECT "Actor", "Creation", "Generation", "JobKey", "Worker", "Attempt", "AttemptNumber",
                "Deadline", "Slot", "EnteredAt", "ReceiptUntil", "ReceiptResult", "PendingResult" IS NOT NULL AS "Pending"
            FROM "FoundationWorkerAssignments" WHERE "Tenant" = {Tenant} ORDER BY "Generation"
            """).ToArrayAsync(token);

    private static (AssignmentRow Identity, string Digest) ReceiptSnapshot(AssignmentRow row) =>
        (row with { ReceiptResult = null }, Convert.ToHexString(row.ReceiptResult!));

    private sealed record AssignmentRow(string Actor, long Creation, long Generation, string JobKey, string Worker, string Attempt,
        int AttemptNumber, long Deadline, int? Slot, long? EnteredAt, long? ReceiptUntil, byte[]? ReceiptResult, bool Pending);

    private static ValueTask<bool> Protect(PendingRootStart pending, CancellationToken _) =>
        ValueTask.FromResult(pending.Type == Kind && PendingRootStart.OwnsIssuance(pending.Issuance));

    private static void Fail(string message) => throw new InvalidOperationException(message);

    private static void Check(bool success, string message)
    {
        if (!success) Fail(message);
        Console.WriteLine("ok " + message);
    }

    private sealed class PairActor(bool replay) : Contract.IActorType
    {
        private int _entries;
        internal int Entries => Volatile.Read(ref _entries);
        internal TaskCompletionSource<string> EnteredA { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<string> EnteredB { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Type => Kind;
        public bool Withholds(Contract.ActorHeader header) => false;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => new([], [], []);

        public async ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token)
        {
            Interlocked.Increment(ref _entries);
            Check(!replay && job.AttemptNumber == 1 && job.Key is "a" or "b", "only an original pair callback enters");
            if (job.Key == "a")
            {
                EnteredA.SetResult(job.AttemptId);
                await Release.Task.WaitAsync(token);
            }
            else
            {
                await EnteredA.Task.WaitAsync(token);
                EnteredB.SetResult(job.AttemptId);
            }
            return job.Key;
        }

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            var labels = turn.Header.Labels.ToDictionary(StringComparer.Ordinal);
            foreach (var input in turn.Inbox)
                if (input.Kind == Contract.Kinds.Start)
                {
                    turn.State = "waiting";
                    turn.StartJob("a", timeout: TimeSpan.FromSeconds(45));
                    turn.StartJob("b", timeout: TimeSpan.FromSeconds(45));
                }
                else if (input is { Kind: Contract.Kinds.JobFinished, Payload: { } payload })
                {
                    var result = Json.Read<Contract.JobFinished>(payload);
                    Check(result.Error is null && result.Result is { } body && Json.Read<string>(body) == result.Key &&
                        result.Key is "a" or "b" && labels.TryAdd("applied-" + result.Key, "true"),
                        "the owner applies each exact callback result once");
                    turn.SetHeader(turn.Header.TypeData, labels);
                    if (labels.ContainsKey("applied-a") && labels.ContainsKey("applied-b"))
                        turn.End(Contract.ActorStatus.Finished);
                }
            return ValueTask.CompletedTask;
        }
    }
}
