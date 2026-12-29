namespace Elsa.Workflows.Engine.Durable;

/// <summary>The partitions that a local commit gave work. Each waits at most once.</summary>
internal sealed class PendingScopes(int partitions, TimeSpan poll) : IDisposable
{
    private readonly SweepWake _wake = new(poll);
    private readonly Lock _gate = new();
    private readonly bool[] _pending = new bool[partitions];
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
            if (_pending[scope]) return;
            _pending[scope] = true;
            _scopes.Enqueue(scope);
            _wake.Signal();
        }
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

    internal Task<SweepReason> WaitAsync(CancellationToken stop) => _wake.WaitAsync(stop);

    public void Dispose() => _wake.Dispose();

    // If a tick and a hint were ready together, the periodic sweep ran first.
    internal void SignalRemaining()
    {
        lock (_gate)
            if (_scopes.Count != 0) _wake.Signal();
    }
}
