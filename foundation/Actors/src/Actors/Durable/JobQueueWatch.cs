using System.Collections.Concurrent;
using Elsa.Actors.Metrics;

namespace Elsa.Actors.Durable;

/// <summary>
/// Tells the host when too many jobs of a worker pool wait. The queue is full when the pickup of a tenant always finds more work, and
/// at least <see cref="FullAt"/> jobs wait for each one that runs. A host whose pickup runs out of work can start a new job at once,
/// however many jobs wait for the limit of their own workflow. For a pool that this host is not in, the watch counts the jobs that a
/// free worker could start.
/// </summary>
/// <param name="pools">The pools that the host is in.</param>
/// <param name="otherPools">The pools that it only watches.</param>
internal sealed class JobQueueWatch(IReadOnlyList<string> tenants, IReadOnlyList<string> pools, IReadOnlyList<string> otherPools, int jobsPerHost,
    int jobsPerWorkflow, Action<JobQueueState> changed, TimeProvider clock)
{
    internal const int FullAt = 4;
    // Keeps the count a short index read, however long the queue is.
    private const int MostCounted = 10_000;
    private static readonly TimeSpan BusyFor = TimeSpan.FromSeconds(2);
    // Counting the jobs of another pool also reads their workflows.
    private static readonly TimeSpan OthersEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StuckFor = TimeSpan.FromMinutes(1);

    // Null while the pickup of the queue waits for more work.
    private readonly ConcurrentDictionary<JobQueue, long?> _busySince = new(
        from tenant in tenants from pool in pools select KeyValuePair.Create(new JobQueue(tenant, pool), (long?)clock.GetTimestamp()));
    private readonly Pool[] _pools = [.. pools.Select(name => new Pool(name, IsOther: false)), .. otherPools.Select(name => new Pool(name, IsOther: true))];

    private sealed record Pool(string Name, bool IsOther)
    {
        internal bool IsFull { get; set; }
        internal bool IsStuck { get; set; }
        internal int Stranded { get; set; }
        internal long? CountedAt { get; set; }
        /// <summary>When the watch first saw that jobs wait and none runs, or null when that is not so.</summary>
        internal long? StandsStillSince { get; set; }
    }

    /// <summary>For each pool that the host is not in, how many jobs wait while it stands still.</summary>
    internal IEnumerable<(string Name, int Jobs)> Stranded => _pools.Where(pool => pool.IsOther).Select(pool => (pool.Name, pool.Stranded));

    /// <summary>The pickup of a queue found all work it can start, and waits for more.</summary>
    internal void Idle(JobQueue queue) => _busySince[queue] = null;
    internal void Busy(JobQueue queue) => _busySince.TryUpdate(queue, clock.GetTimestamp(), null);

    internal async Task RunAsync(IWorkerJobStore store, Action<Exception> reportError, TimeSpan poll, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(poll);
        EngineMetrics.StrandedJobs.Add(this);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                try { await LookAsync(store.CountWorkerJobsAsync, stop); }
                catch (Exception error) when (!stop.IsCancellationRequested) { reportError(error); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { EngineMetrics.StrandedJobs.Remove(this); }
    }

    internal async Task LookAsync(Func<JobQueue, int, int?, CancellationToken, Task<WorkerJobCount>> count, CancellationToken stop)
    {
        foreach (var pool in _pools)
        {
            if (pool.IsOther && pool.CountedAt is not null && !HasPassed(OthersEvery, pool.CountedAt)) continue;
            pool.CountedAt = clock.GetTimestamp();
            var (waiting, running) = (0, 0);
            if (pool.IsOther || tenants.Any(tenant => HasPassed(BusyFor, _busySince[new(tenant, pool.Name)])))
                foreach (var tenant in tenants)
                {
                    var jobs = await count(new(tenant, pool.Name), MostCounted, pool.IsOther ? jobsPerWorkflow : null, stop);
                    waiting += jobs.Waiting;
                    running += jobs.Running;
                }

            // Half the limit ends it, so that the queue does not change its answer with every job.
            var limit = Math.Min(MostCounted, (long)FullAt * Math.Max(running, jobsPerHost));
            var isFull = waiting >= (pool.IsFull ? limit / 2 : limit);
            pool.StandsStillSince = pool.IsOther && waiting > 0 && running == 0 ? pool.StandsStillSince ?? clock.GetTimestamp() : null;
            var isStuck = HasPassed(StuckFor, pool.StandsStillSince);
            pool.Stranded = isStuck ? waiting : 0;
            if (isFull == pool.IsFull && isStuck == pool.IsStuck) continue;
            (pool.IsFull, pool.IsStuck) = (isFull, isStuck);
            changed(new(pool.Name, isFull, isStuck, waiting, running));
        }
    }

    private bool HasPassed(TimeSpan time, long? since) => since is { } start && clock.GetElapsedTime(start) >= time;
}
