using System.Collections.Concurrent;
using System.Data.Common;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Runtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

internal static class WorkerDiscoveryBoundaries
{
    private const string Kind = "worker-discovery-boundaries";
    private const string Tenant = "bench-boundary";

    internal static async Task<int> RunAsync(bool inBatch, bool sparseSweep = false)
    {
        var partitions = sparseSweep ? 130 : 66;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = budget.Token;
        var probe = new ScopeProbe(sparseSweep);
        var binding = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
            throw new InvalidOperationException("Set a fresh private PostgreSQL database.");
        var dbOptions = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(binding).AddInterceptors(probe).Options;
        var eventHost = new RootPublicEventHost(Kind, true);
        KernelDb Open() => KernelDb.ForPostgresWorkerPickupQualification(dbOptions, eventHost);
        var store = new EfStore(Open, postgres: true, fenceInBatch: inBatch) { CommitSql = CommitSql.Owned };
        await using (var db = Open())
        {
            Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "fresh PostgreSQL store");
            await store.CreateAsync(partitions);
            await store.InstallPreviewRootSchemaAsync(token);
        }
        await store.EnableRootSelfSendsAsync(token);
        await store.EnableRootJobsAsync(token);
        await store.EnableRootChildrenAsync(token);
        var actor = new ProbeActor();
        var roots = store.BindWorkerNode(actor.Withholds);
        ActorAdapter CreateAdapter() => new(store.WorkerHeaders(roots), actor, store.RootSelfIssuer,
            rootJobHandle: store.RootJobHandle, rootTimedJobClock: store.ReadRootTimedJobPublicationTimeAsync);
        var adapter = CreateAdapter();
        var options = new WorkerOptions { Partitions = partitions, Lease = TimeSpan.FromSeconds(45) };
        await using var owner = Worker.ForNode("boundary-owner", store, adapter, options);
        await using var successor = Worker.ForNode("boundary-successor", store, adapter, options);
        int[] initial = sparseSweep ? [0, 1, 2, 5, 7, 64, 65] : [0, 1, 2, 5, 64, 65];
        await owner.GainSetAsync(initial, token);
        Check(owner.Fences.Select(fence => fence.Partition).SequenceEqual(initial),
            $"the initial owner takes {initial.Length} of the {partitions} physical scopes");
        var oldLostEpoch = owner.EpochOf(1);
        var oldGainEpoch = owner.EpochOf(2);
        foreach (var (scope, data) in new (int, string)[] { (0, "page"), (1, "lost"), (5, "expiry"), (64, "tail-a"), (65, "tail-b") })
            await StartAsync(scope, data);
        if (sparseSweep) await StartAsync(7, "filler");
        else await StartAsync(2, "gained");
        var expected = sparseSweep ? 65 : 30;
        await DriveAsync(async () => (await ReadAssignmentsAsync()).Length == expected);
        var seeded = await ReadAssignmentsAsync();
        Check(seeded.Count(row => row.Partition == 0) == 25 && seeded.All(row => row is { Number: 0, Slot: null, EnteredAt: null }),
            $"all {expected} jobs were authored through protected roots, including a raw full page plus one");

        var pickupStore = (IWorkerJobStore)store;
        if (sparseSweep)
            Check(await pickupStore.ReadSparseWorkerScopesAsync(Tenant, WorkerScan.Queued, token) is null,
                "65 raw queue rows refuse a partial snapshot even when many share a scope");
        var expiringJob = (await pickupStore.ReadQueuedWorkerJobsAsync(Tenant, 5, null, 24, token)).Jobs.Single();
        var expiringRoute = await pickupStore.ReadQueuedWorkerDispatchAsync(expiringJob, token) ??
            throw new InvalidOperationException("The expiry route is missing.");
        var expired = await pickupStore.TryGrantDispatchedWorkerJobAsync(expiringRoute,
            "local-11111111111111111111111111111111", 2, TimeSpan.FromSeconds(1), token);
        Check(expired is { AttemptNumber: 1, Slot: 1 } && expired.Job.Partition == 5 && expired.Origin.Partition == 5,
            "the exact rooted expiry control holds a real local-worker grant");
        int[] leaving = sparseSweep ? [2, 5, 7] : [2, 5];
        Check((await owner.LoseAsync(leaving, token)).SequenceEqual(leaving) &&
            await ReadOwnerAsync(2) is null && await ReadOwnerAsync(5) is null,
            "acquisition and expiry controls begin with physically unowned scopes");
        Check(owner.Fences.Select(fence => fence.Partition).SequenceEqual([0, 1, 64, 65]),
            "only four executor scopes are visible to the initial pickup");

        if (sparseSweep)
        {
            var sparse = await pickupStore.ReadSparseWorkerScopesAsync(Tenant, WorkerScan.Queued, token);
            Check(sparse is { Length: 64 } && sparse.Count(scope => scope == 7) == 36 && !sparse.Contains(2),
                "an exact 64-row snapshot is complete and excludes the yet-unissued job");
            Check(await pickupStore.ReadSparseWorkerScopesAsync(Tenant + "-other", WorkerScan.Queued, token) is [] &&
                await pickupStore.ReadSparseWorkerScopesAsync(Tenant, WorkerScan.Staged, token) is [] &&
                await pickupStore.ReadSparseWorkerScopesAsync(Tenant, WorkerScan.Assigned, token) is [5],
                "tenant isolation and the distinct staged and assigned predicates hold");
        }

        var errors = new ConcurrentQueue<Exception>();
        var routes = new ConcurrentQueue<Route>();
        var resultEndpoint = new QualifiedWorkerResults();
        resultEndpoint.Attach(store, owner, new Watchdog(TimeSpan.FromSeconds(20),
            message => errors.Enqueue(new InvalidOperationException(message))), _ => { });
        var pickup = new QualifiedWorkerPickup(Tenant, RouteAsync, TimeSpan.FromSeconds(5));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        probe.Arm();
        // The acquired job must be found in the held sweep without a publication wake.
        var workerLoop = pickup.RunAsync(pickupStore, sparseSweep ? CreateAdapter() : adapter, resultEndpoint.AcceptStagedAsync, partitions,
            owner.Holds, () => stop.IsCancellationRequested, errors.Enqueue, TimeSpan.FromMilliseconds(150), stop.Token);
        try
        {
            var held = await probe.Held.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Check(sparseSweep ? held.Scan == "sparse-queued" : held is { Scan: "queued", Scopes: [0, 1] },
                "the first outstanding hint uses the expected discovery path");
            Check((await owner.LoseAsync([1], token)).SequenceEqual([1]) && await successor.GainAsync(1, token) &&
                successor.EpochOf(1) > oldLostEpoch && await owner.GainAsync(2, token) && owner.EpochOf(2) > oldGainEpoch &&
                !owner.Holds(1) && owner.Holds(2),
                "the store commits an owner change and acquisition while the original hint remains outstanding");
            Check(await ReadOwnerAsync(1) == "boundary-successor" && await ReadOwnerAsync(2) == "boundary-owner",
                "independent database read confirms both ownership changes");
            if (sparseSweep)
            {
                await StartAsync(2, "gained");
                Check(await owner.GainAsync(7, token), "filler scope temporarily acquired");
                await StartAsync(7, "late-filler");
                await DriveAsync(async () => (await ReadAssignmentsAsync()).Length == 70);
                Check((await owner.LoseAsync([7], token)).SequenceEqual([7]),
                    "the next sweep stays dense after the four allowed jobs settle");
            }
            probe.Release.TrySetResult();

            await DriveAsync(async () =>
            {
                var rows = await ReadAssignmentsAsync();
                return actor.Applied.Count >= 4 &&
                    rows.Single(row => row.Partition == 0 && row.Generation == 24).HasReceipt &&
                    new[] { 2, 64, 65 }.All(scope => rows.Single(row => row.Partition == scope).HasReceipt) &&
                    rows.Single(row => row.Partition == 5) is { Number: 1, Slot: null, Attempt: null } &&
                    probe.Queries.Any(query => query is { Scan: "queued", Scopes: [64, 65] });
            });

            var seen = routes.ToArray();
            var acquired = seen.First(route => route.Partition == 2);
            if (sparseSweep)
            {
                Check(acquired.SparseSweep == 1 && seen.All(route => route.Partition is not (1 or 7)),
                    "the acquired job uses the authoritative page in the first sweep and unowned scopes never route");
                Check(!probe.BatchedFirstQueuedSweep && probe.Queries.Any(query => query.Scan == "sparse-staged") &&
                    probe.Queries.Any(query => query is { Scan: "queued", Scopes: [64, 65] }),
                    "the sparse sweep skips batch probes, while overflow preserves the queued tail through batching");
                Check(errors.ToArray() is [ScopeProbe.ControlledHintFailure] &&
                    probe.Queries.Any(query => query is { Scan: "assigned", Scopes.Length: 64 } && query.Scopes[0] == 0 && query.Scopes[^1] == 63) &&
                    probe.Queries.Any(query => query is { Scan: "assigned", Scopes: [128, 129] }),
                    "a failed sparse expiry hint is reported once and falls back through the last physical scope");
            }
            else
            {
                Check(acquired.FirstBlock == 1 && seen.All(route => route.Partition != 1),
                    "the acquired scope uses the authoritative page in the same sweep and the lost scope never routes");
                Check(probe.Queries.Any(query => query is { Scan: "queued", Scopes: [64, 65] }) &&
                    probe.Queries.Any(query => query is { Scan: "staged", Scopes: [64, 65] }) &&
                    probe.Queries.Any(query => query is { Scan: "assigned", Scopes.Length: 64 } && query.Scopes[0] == 0 && query.Scopes[^1] == 63) &&
                    probe.Queries.Any(query => query is { Scan: "assigned", Scopes: [64, 65] }),
                    "the scope boundary reads 64 then two origins and preserves the tail for queued and staged discovery");
                Check(probe.Failed == 1 && errors.ToArray() is [ScopeProbe.ControlledHintFailure] &&
                    seen.Any(route => route.Partition is 64 or 65 && route.TailBlock == 1),
                    "the failed tail hint reports once and falls back to the authoritative read in the failed sweep");
            }
            Check(seen.Where(route => route.Partition == 0).Take(25).Select(route => route.Generation)
                    .SequenceEqual(Enumerable.Range(0, 25).Select(i => (long)i)),
                "all 24 raw records precede the next-page job even though every first-page route refuses");

            var final = await ReadAssignmentsAsync();
            Check(final.Single(row => row.Partition == 1) is { Number: 0, Slot: null, Attempt: null, EnteredAt: null } &&
                final.Count(row => row is { Partition: 0, Generation: < 24, Number: 0, Slot: null, HasReceipt: false }) == 24,
                "lost scope and refused first page retain their original unentered assignments");
            var freed = final.Single(row => row.Partition == 5);
            Check(await ReadOwnerAsync(5) is null && freed is { Slot: null, Number: 1, HasReceipt: false, Attempt: null } &&
                freed.Deadline == expired!.Deadline && freed.OriginPartition == 5 &&
                !await pickupStore.TryExpireWorkerGrantAsync(expired, token),
                "expiry releases the exact unowned origin without altering its job deadline or reviving the stale grant");
            Check(actor.Entries.Count == 4 && actor.Applied.Count == 4 &&
                final.Count(row => row is { HasReceipt: true, Number: 1, Slot: null }) == 4,
                "four permitted callbacks entered and applied exactly once with four first-attempt receipts");
        }
        finally
        {
            probe.Release.TrySetResult();
            stop.Cancel();
            await workerLoop;
        }
        return 0;

        ValueTask<bool> RouteAsync(QueuedWorkerDispatch dispatch, CancellationToken _)
        {
            var job = dispatch.Queued.Job;
            routes.Enqueue(new(job.Partition, job.Generation, probe.SparseSweep, probe.FirstBlock, probe.TailBlock));
            return ValueTask.FromResult(dispatch.Model == Kind && dispatch.Executable == Kind && job.Tenant == Tenant &&
                (job.Partition != 0 || job.Generation == 24));
        }

        async Task StartAsync(int target, string data)
        {
            var pressure = RootAdmissionPressure.CreateDefault();
            pressure.Refresh(Enumerable.Range(0, partitions).Where(scope => scope != target)
                .ToDictionary(scope => scope, _ => pressure.Backlog.HighWater + 1), nodes: 1);
            var ingress = new PostgresRootAdmission(Open, TimeSpan.FromMinutes(10), lockOrdinaryWrites: true, pressure);
            var spec = new StartSpec(Kind, data, Labels: StartLabels.Encode(new Dictionary<string, string> { ["executable"] = Kind }));
            var started = await ingress.AdmitProtectedRootStartAsync(Tenant, data, spec, Protect, token, token);
            if (started is not { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null } ||
                await ingress.ResolveAsync(Tenant, started.Actor.Value.Id, token) is not { } birth || new InstanceRef(birth.Id).Partition != target)
                throw new InvalidOperationException($"Protected fixture placement failed for scope {target}.");
        }

        async Task DriveAsync(Func<Task<bool>> condition)
        {
            using var until = CancellationTokenSource.CreateLinkedTokenSource(token);
            until.CancelAfter(TimeSpan.FromSeconds(12));
            while (!await condition())
            {
                await owner.WokenAsync(null, until.Token);
                await owner.RunAsync(until.Token);
                if (!owner.Holds(0)) throw new InvalidOperationException("Fixture lost its stable scope.");
                await Task.Delay(20, until.Token);
            }
        }

        async Task<Row[]> ReadAssignmentsAsync()
        {
            await using var db = Open();
            return await db.Database.SqlQuery<Row>($"""
                SELECT "Partition", "OriginPartition", "Generation", "AttemptNumber" AS "Number", "Slot", "Attempt", "EnteredAt",
                  "Deadline", "ReceiptUntil" IS NOT NULL AS "HasReceipt"
                FROM "FoundationWorkerAssignments" WHERE "Tenant" = {Tenant}
                """).ToArrayAsync(token);
        }

        async Task<string?> ReadOwnerAsync(int partition)
        {
            await using var db = Open();
            return await db.Database.SqlQuery<string?>($"""SELECT "Owner" AS "Value" FROM "Partitions" WHERE "Id" = {partition}""").SingleAsync(token);
        }

        static ValueTask<bool> Protect(PendingRootStart pending, CancellationToken _) =>
            ValueTask.FromResult(pending.Type == Kind && PendingRootStart.OwnsIssuance(pending.Issuance));
    }

    private sealed record Route(int Partition, long Generation, int SparseSweep, int FirstBlock, int TailBlock);
    private sealed record Row(int Partition, int OriginPartition, long Generation, int Number, int? Slot, string? Attempt,
        long? EnteredAt, long Deadline, bool HasReceipt);

    private sealed class ScopeProbe(bool sparseSweep) : DbCommandInterceptor
    {
        private int _armed;
        private int _firstBlock;
        private int _tailBlock;
        private int _failed;
        private int _sparseSweep;
        private int _assignedReads;
        private int _batchedFirstQueuedSweep;
        internal readonly TaskCompletionSource<Query> Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ConcurrentQueue<Query> Queries = new();
        internal int FirstBlock => Volatile.Read(ref _firstBlock);
        internal int TailBlock => Volatile.Read(ref _tailBlock);
        internal int Failed => Volatile.Read(ref _failed);
        internal int SparseSweep => Volatile.Read(ref _sparseSweep);
        internal bool BatchedFirstQueuedSweep => Volatile.Read(ref _batchedFirstQueuedSweep) != 0;

        internal void Arm() => Volatile.Write(ref _armed, 1);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _armed) == 0 || ReadQuery(command) is not { } query) return ValueTask.FromResult(result);
            Queries.Enqueue(query);
            if (!sparseSweep)
            {
                if (query.Scan == "queued" && query.Scopes[0] < 64) Interlocked.Increment(ref _firstBlock);
                if (query is { Scan: "queued", Scopes: [64, 65] } && Interlocked.Increment(ref _tailBlock) == 1)
                {
                    Interlocked.Increment(ref _failed);
                    throw new ControlledHintFailure();
                }
                return ValueTask.FromResult(result);
            }
            if (query.Scan == "sparse-queued") Interlocked.Increment(ref _sparseSweep);
            if (query.Scan == "queued" && SparseSweep == 1) Volatile.Write(ref _batchedFirstQueuedSweep, 1);
            if (query.Scan == "sparse-assigned" && Interlocked.Increment(ref _assignedReads) == 1)
                throw new ControlledHintFailure();
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
            CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _armed) != 0 && ReadQuery(command) is { } query &&
                (query.Scan == "sparse-queued" || query is { Scan: "queued", Scopes: [0, 1] }) && Held.TrySetResult(query))
                await Release.Task.WaitAsync(cancellationToken);
            return result;
        }

        private static Query? ReadQuery(DbCommand command)
        {
            if (command.CommandText.Contains("/* sparse-queued */", StringComparison.Ordinal)) return new("sparse-queued", []);
            if (command.CommandText.Contains("/* sparse-staged */", StringComparison.Ordinal)) return new("sparse-staged", []);
            if (command.CommandText.Contains("/* sparse-assigned */", StringComparison.Ordinal)) return new("sparse-assigned", []);
            if (!command.CommandText.Contains("worker-scope-", StringComparison.Ordinal)) return null;
            var scan = command.CommandText.Contains("worker-scope-queued", StringComparison.Ordinal) ? "queued"
                : command.CommandText.Contains("worker-scope-staged", StringComparison.Ordinal) ? "staged" : "assigned";
            var scopes = command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value).OfType<int[]>().Single();
            return new(scan, scopes);
        }

        internal sealed record Query(string Scan, int[] Scopes);
        internal sealed class ControlledHintFailure : Exception;
    }

    private sealed class ProbeActor : Contract.IActorType
    {
        internal readonly ConcurrentDictionary<string, bool> Entries = new();
        internal readonly ConcurrentDictionary<string, bool> Applied = new();
        public string Type => Kind;
        public bool Withholds(Contract.ActorHeader header) => false;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => new([], [], []);

        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token)
        {
            if (!Entries.TryAdd(job.Arguments + "/" + job.Key, true)) throw new InvalidOperationException("Duplicate entry.");
            return ValueTask.FromResult<object?>(job.Key);
        }

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            foreach (var input in turn.Inbox)
                if (input.Kind == Contract.Kinds.Start)
                {
                    turn.State = "waiting";
                    var count = turn.Header.TypeData switch { "page" => 25, "filler" => 36, "late-filler" => 4, _ => 1 };
                    for (var index = 0; index < count; index++)
                        turn.StartJob("job-" + index, turn.Header.TypeData, TimeSpan.FromSeconds(35));
                }
                else if (input is { Kind: Contract.Kinds.JobFinished, Payload: { } payload })
                {
                    var result = Json.Read<Contract.JobFinished>(payload);
                    if (result.Error is not null || !Applied.TryAdd(turn.Header.TypeData + "/" + result.Key, true))
                        throw new InvalidOperationException("Duplicate or unsuccessful application.");
                    if (turn.Header.TypeData != "page") turn.End(Contract.ActorStatus.Finished);
                }
            return ValueTask.CompletedTask;
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("ok " + message);
    }
}
