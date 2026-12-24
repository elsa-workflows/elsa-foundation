using System.Collections.Concurrent;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Sqlite;
using Kernel.Runtime.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

internal static partial class WorkerPickupRouteChecks
{
    internal static async Task<int> RunCapacityAsync(bool fenceInBatch)
    {
        await VerifyCapacityAsync(fenceInBatch, 3, singleWorker: true);
        foreach (var limit in new[] { 1, 2, 3 })
            await VerifyCapacityAsync(fenceInBatch, limit);
        return 0;
    }

    private static async Task VerifyCapacityAsync(bool fenceInBatch, int limit, bool singleWorker = false)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = budget.Token;
        var folder = Directory.CreateTempSubdirectory(Kind);
        try
        {
            var path = await SqliteEmbeddedHosting.InstallShippedFileAsync(Path.Combine(folder.FullName, "capacity.db"),
                token, Format, new RootPublicEventHost(Kind, true));
            var scope = Elsa.ActorFoundation.TestSupport.ContractScopes.Bind("default");
            var requests = SqliteEmbeddedHosting.CreateRequests(path, Kind, Kind, qualificationFormat: Format, protectRootStart: Protect);
            var starts = requests.BindProtectedRootStarts(scope);
            var reads = SqliteEmbeddedHosting.CreateFoundationReads(path, qualificationFormat: Format);
            var errors = new ConcurrentQueue<Exception>();
            using var release = new ManualResetEventSlim();
            var entered = new ConcurrentDictionary<string, byte>();
            var filled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var atCapacity = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var bothRoutes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var routeCount = 0;
            var actor = new Probe
            {
                Callback = (job, stop) =>
                {
                    if (!entered.TryAdd(job.Key, 0)) throw new InvalidOperationException("Duplicate entry.");
                    if (entered.Count == limit + 1) atCapacity.TrySetResult();
                    else if (entered.Count == (singleWorker ? 1 : limit)) filled.TrySetResult();
                    release.Wait(stop);
                    return job.Key;
                }
            };
            // Leave room for one other origin. Exercise the default without specifying it.
            var pickup = singleWorker
                ? new QualifiedWorkerPickup(scope.Tenant, Eligible, TimeSpan.FromSeconds(3), localConcurrency: 1, originLimit: limit)
                : limit == 2
                ? new QualifiedWorkerPickup(scope.Tenant, Eligible, localConcurrency: 3)
                : new QualifiedWorkerPickup(scope.Tenant, Eligible, localConcurrency: limit + 1, originLimit: limit);
            await using var runtime = await SqliteEmbeddedHosting.StartFoundationAsync(path, Kind, actor,
                message => throw new InvalidOperationException(message),
                new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(100) }, fenceInBatch, token, errors.Enqueue, requests,
                workerPickup: pickup);
            try
            {
                var first = await StartAsync("refill");
                await filled.Task.WaitAsync(token);
                if (singleWorker)
                {
                    var firstKey = entered.Keys.First();
                    var generation = Array.IndexOf(RefillKeys, firstKey);
                    var initial = await ReadLeaseAsync(path, scope.Tenant, first, generation, token);
                    Check(initial is { Number: 1, EnteredAt: not null, Until: not null, Slot: not null },
                        "first eligible callback has an entered grant");
                    LeaseSnapshot current;
                    do
                    {
                        await Task.Delay(20, token);
                        current = await ReadLeaseAsync(path, scope.Tenant, first, generation, token);
                    } while (current.Until == initial.Until);
                    Check(current.Until > initial.Until && current with { Until = initial.Until } == initial && entered.Count == 1,
                        "one local execution slot holds across renewal despite two eligible routes and three workflow slots");
                    for (var i = 0; i < RefillKeys.Length; i++)
                        if (i != generation)
                            Check(await ReadLeaseAsync(path, scope.Tenant, first, i, token) is { Number: 0, Slot: null, EnteredAt: null },
                                "local saturation leaves the next grant unspent");
                    release.Set();
                    await FinishedAsync(first);
                    Check(errors.IsEmpty && actor.Entries == RefillKeys.Length, "all queued work drains once on the same host");
                    return;
                }
                var options = new DbContextOptionsBuilder<KernelDb>().UseSqlite(new SqliteConnectionStringBuilder
                    { DataSource = path, ForeignKeys = true, Pooling = false }.ToString()).Options;
                IWorkerJobStore jobs = new EfStore(() => KernelDb.ForSqliteRootRuntime(options,
                    new SqliteAdmissionDefinitions(), Format, new RootPublicEventHost(Kind, true)), false, fenceInBatch);
                var page = await jobs.ReadQueuedWorkerJobsAsync(scope.Tenant, 0, null, 24, token);
                Check(page.Jobs.Length == RefillKeys.Length - limit && page.Jobs.All(row => row.OccupiedSlots == limit),
                    $"queued siblings remain visible with the exact count of {limit} occupied slots");
                var other = await StartAsync("held");
                await atCapacity.Task.WaitAsync(token);
                var leases = new List<LeaseSnapshot>();
                for (var generation = 0; generation < RefillKeys.Length; generation++)
                    leases.Add(await ReadLeaseAsync(path, scope.Tenant, first, generation, token));
                Check(entered.Count == limit + 1 && entered.ContainsKey("held") &&
                    leases.Count(l => l is { Number: 1, Slot: not null, EnteredAt: not null }) == limit &&
                    leases.Count(l => l is { Number: 0, Slot: null, EnteredAt: null }) == RefillKeys.Length - limit &&
                    await ReadLeaseAsync(path, scope.Tenant, other, 0, token) is { Number: 1, Slot: 1, EnteredAt: not null },
                    $"a limit of {limit} leaves one local slot for a different workflow while queued jobs have no grant");
                release.Set();
                await FinishedAsync(first);
                await FinishedAsync(other);
                Check(errors.IsEmpty && actor.Entries == RefillKeys.Length + 1,
                    $"both workflows finish with one entry per job at limit {limit}");
            }
            finally { release.Set(); }

            async ValueTask<bool> Eligible(QueuedWorkerDispatch dispatch, CancellationToken stop)
            {
                if (!singleWorker) return true;
                // Both lookups must be in flight before the first callback can occupy the only worker slot.
                if (Interlocked.Increment(ref routeCount) == 2) bothRoutes.TrySetResult();
                await bothRoutes.Task.WaitAsync(stop);
                return true;
            }

            async Task<Contract.ActorRef> StartAsync(string data)
            {
                var result = await starts.StartAsync(data, Spec(data), token);
                Check(result is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "protected start accepted");
                return result.Actor!.Value;
            }

            async Task FinishedAsync(Contract.ActorRef target)
            {
                while ((await reads.GetAsync(scope, target, token))?.Header.Status != Contract.ActorStatus.Finished)
                    await Task.Delay(20, token);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
