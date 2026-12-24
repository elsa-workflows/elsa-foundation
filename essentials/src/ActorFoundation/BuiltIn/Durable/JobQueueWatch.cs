namespace Kernel.Durable;

/// <summary>
/// Tells the host when too many jobs wait. The queue is full when the pickup of a tenant always finds more work, and at least
/// <see cref="FullAt"/> jobs wait for each one that runs. A host whose pickup runs out of work can start a new job at once,
/// however many jobs wait for the limit of their own workflow.
/// </summary>
internal sealed class JobQueueWatch(IReadOnlyList<string> tenants, int jobsPerHost, Action<JobQueueState> changed)
{
    internal const int FullAt = 4;
    // Keeps the count a short index read, however long the queue is.
    private const int MostCounted = 10_000;
    private static readonly TimeSpan BusyFor = TimeSpan.FromSeconds(2);

    private readonly long[] _busySince = Enumerable.Repeat(Environment.TickCount64, tenants.Count).ToArray();
    private bool _full;

    /// <summary>The pickup of a tenant found all work it can start, and waits for more.</summary>
    internal void Idle(int tenant) => Volatile.Write(ref _busySince[tenant], long.MaxValue);
    internal void Busy(int tenant) => Interlocked.CompareExchange(ref _busySince[tenant], Environment.TickCount64, long.MaxValue);

    internal async Task RunAsync(IWorkerJobStore store, Action<Exception> reportError, TimeSpan poll, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(poll);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                try { await LookAsync(store, stop); }
                catch (Exception error) when (!stop.IsCancellationRequested) { reportError(error); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task LookAsync(IWorkerJobStore store, CancellationToken stop)
    {
        var (waiting, running) = (0, 0);
        var since = Environment.TickCount64 - (long)BusyFor.TotalMilliseconds;
        if (Enumerable.Range(0, tenants.Count).Any(tenant => Volatile.Read(ref _busySince[tenant]) <= since))
            foreach (var tenant in tenants)
            {
                var jobs = await store.CountWorkerJobsAsync(tenant, MostCounted, stop);
                waiting += jobs.Waiting;
                running += jobs.Running;
            }
        // Half the limit ends it, so that the queue does not change its answer with every job.
        var limit = Math.Min(MostCounted, (long)FullAt * Math.Max(running, jobsPerHost));
        var full = waiting >= (_full ? limit / 2 : limit);
        if (full == _full) return;
        _full = full;
        changed(new(full, waiting, running));
    }
}
