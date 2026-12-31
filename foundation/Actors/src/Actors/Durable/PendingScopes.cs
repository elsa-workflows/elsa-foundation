namespace Elsa.Actors.Durable;

/// <summary>The partitions that a local commit gave work. Each waits at most once.</summary>
internal sealed class PendingScopes(int partitions, TimeSpan poll) : IDisposable
{
    private readonly SweepWake _wake = new(poll);
    private readonly Lock _gate = new();
    private readonly bool[] _pending = new bool[partitions];
    private readonly bool[] _jobsWait = new bool[partitions];
    private readonly Queue<int> _scopes = new();

    internal void Signal(int scope)
    {
        if ((uint)scope >= (uint)_pending.Length) return;
        if (_pending.Length == 1)
        {
            _wake.Signal();
            return;
        }
        lock (_gate)
        {
            _jobsWait[scope] = true;
            if (_pending[scope]) return;
            _pending[scope] = true;
            _scopes.Enqueue(scope);
            _wake.Signal();
        }
    }

    /// <summary>
    /// Signals a partition that had jobs when it was last read, or that got one since. A job that waits for the time of its next attempt
    /// is not in such a read: the regular pass over all partitions finds it.
    /// </summary>
    internal void SignalIfJobsWait(int scope)
    {
        if ((uint)scope >= (uint)_pending.Length) return;
        lock (_gate)
            if (_pending.Length > 1 && !_jobsWait[scope]) return;
        Signal(scope);
    }

    /// <summary>What a read of the partition found. A signal that came during that read is about a later moment.</summary>
    internal void Found(int scope, bool jobs)
    {
        lock (_gate) _jobsWait[scope] = jobs || _pending[scope];
    }

    internal bool HasPending
    {
        get { lock (_gate) return _scopes.Count != 0; }
    }

    internal bool TryTake(out int scope)
    {
        lock (_gate)
        {
            if (!_scopes.TryDequeue(out scope)) return false;
            _pending[scope] = false;
            return true;
        }
    }

    internal void Wake() => _wake.Signal();

    internal Task<SweepReason> WaitAsync(CancellationToken stop) => _wake.WaitAsync(stop);

    public void Dispose() => _wake.Dispose();

    // If a tick and a hint were ready together, the periodic sweep ran first.
    internal void SignalRemaining()
    {
        lock (_gate)
            if (_scopes.Count != 0) _wake.Signal();
    }
}
