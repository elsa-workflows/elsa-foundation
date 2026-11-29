namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Coalesces waits for the same run. A pulse only asks callers to reread committed state.</summary>
internal sealed class KernelRunCompletionSignals
{
    private const int MaximumWaiters = 512;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Tenant, string Actor), Entry> _entries = [];
    private int _waiting;

    internal Registration? Subscribe(string tenant, string actor)
    {
        var key = (tenant, actor);
        lock (_gate)
        {
            if (_waiting >= MaximumWaiters) return null;
            if (!_entries.TryGetValue(key, out var entry))
                _entries.Add(key, entry = new());
            entry.Waiters++;
            _waiting++;
            return new(this, key, entry.Completion.Task);
        }
    }

    internal void Pulse(string tenant, string actor)
    {
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (!_entries.TryGetValue((tenant, actor), out var entry)) return;
            completion = entry.Completion;
            entry.Completion = Entry.NewCompletion();
        }
        completion.TrySetResult();
    }

    private void Release((string Tenant, string Actor) key)
    {
        lock (_gate)
        {
            if (--_entries[key].Waiters == 0) _entries.Remove(key);
            _waiting--;
        }
    }

    private sealed class Entry
    {
        internal TaskCompletionSource Completion { get; set; } = NewCompletion();
        internal int Waiters { get; set; }
        internal static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal sealed class Registration(KernelRunCompletionSignals owner, (string Tenant, string Actor) key, Task signal) : IDisposable
    {
        private KernelRunCompletionSignals? _owner = owner;
        internal Task Signal { get; } = signal;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(key);
    }
}
