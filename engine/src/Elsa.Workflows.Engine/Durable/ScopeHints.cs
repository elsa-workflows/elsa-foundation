namespace Elsa.Workflows.Engine.Durable;

/// <summary>
/// Skips partitions without work during one sweep, with one read for many of them. A negative applies only within this sweep. The
/// authoritative page handles positive and unknown scopes. It keeps the requested set, so that an ownership change cannot make an
/// omission authoritative.
/// </summary>
internal sealed class ScopeHints(IWorkerJobStore store, string tenant, int partitions, WorkerScan scan,
    Func<int, bool>? owns, Action<Exception> reportError)
{
    private int _first = -1;
    private int[] _scopes = [];
    private int[]? _present;

    // Avoid speculating on small sweeps. With two batches a hit saves one read and overflow costs one.
    private const int SparseThreshold = 2 * JobWorkers.ScopeBatchSize;
    private readonly bool[]? _owned = owns is null || partitions <= SparseThreshold ? null : new bool[partitions];
    private int[]? _sparse;
    private bool _failed;
    private int _failedPages;

    /// <summary>
    /// Whether the latest read of hints failed, and after it the work on the pages of two partitions too. That isn't the fault of one partition: the
    /// database can't be reached, so the sweep ends instead of trying them all.
    /// </summary>
    internal bool IsDatabaseAway => _failed && Volatile.Read(ref _failedPages) > 1;

    internal void PageFailed() => Interlocked.Increment(ref _failedPages);

    internal void Reset()
    {
        _failed = false;
        _failedPages = 0;
        _first = -1;
        _sparse = null;
    }

    internal async ValueTask<bool> MayHaveWorkAsync(int scope, CancellationToken stop)
    {
        if (_first == -1 && _sparse is null && partitions > SparseThreshold)
        {
            // Capture ownership before the read. A newly acquired partition must use the authoritative page.
            if (_owned is not null)
                for (var index = 0; index < partitions; index++) _owned[index] = owns!(index);
            try { _sparse = await store.ReadSparseWorkerScopesAsync(tenant, scan, stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
            catch (Exception error) { Fail(error); }
        }
        if (_sparse is not null)
            return _owned is not null && !_owned[scope] || Array.IndexOf(_sparse, scope) >= 0;
        var first = scope / JobWorkers.ScopeBatchSize * JobWorkers.ScopeBatchSize;
        if (first != _first)
        {
            _first = first;
            var count = Math.Min(JobWorkers.ScopeBatchSize, partitions - first);
            var scopes = Enumerable.Range(first, count);
            _scopes = owns is null ? scopes.ToArray() : scopes.Where(owns).ToArray();
            _present = null;
            if (_scopes.Length < 2) return true;
            _failed = false;
            _failedPages = 0;
            try { _present = await store.ReadWorkerScopesAsync(tenant, _scopes, scan, stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
            catch (Exception error) { Fail(error); }
        }
        return _present is null || Array.IndexOf(_scopes, scope) < 0 || Array.IndexOf(_present, scope) >= 0;
    }

    private void Fail(Exception error)
    {
        _failed = true;
        reportError(error);
    }
}
