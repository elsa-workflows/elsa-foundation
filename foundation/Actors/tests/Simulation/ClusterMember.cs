using System.Collections.Concurrent;
using Elsa.Actors.Nodes;

namespace Elsa.Actors.Simulation;

/// <summary>Observes the real runtime while a process joins, transfers partitions and leaves.</summary>
public sealed class ClusterMember
{
    private readonly IScopeHost _host;
    public RuntimeNode Node { get; }
    public ConcurrentQueue<string> Turns { get; } = new();
    public ConcurrentQueue<int> Hints { get; } = new();
    public ConcurrentQueue<(int Scope, int Partition)> Forwarded { get; } = new();
    public ConcurrentQueue<int[]> Releases { get; } = new();

    public ClusterMember(string id, IWorkerStore store, IExecutionModel model, int partitions, IWakeSignal? signal,
        Func<CancellationToken, Task>? listen)
    {
        var actors = new WorkflowInstance([model]);
        var host = DurableHost.ForNode(id, store, actors, partitions, new WorkerOptions
            { Partitions = partitions, OnTurn = (actor, _, _) => Turns.Enqueue(actor.Id) });
        _host = new ObservedHost(host, Forwarded, Releases);
        signal?.Listen(actor => Hints.Enqueue(actor.Partition));
        Node = new RuntimeNode(id, store, partitions, new LoopOptions
            { BalanceEvery = TimeSpan.FromMilliseconds(125), HeartbeatEvery = TimeSpan.FromMilliseconds(125),
              PollInterval = signal is not null ? TimeSpan.FromSeconds(3) : TimeSpan.FromMilliseconds(100), Window = TimeSpan.FromSeconds(1) },
            wake: signal, beside: listen);
    }

    public ValueTask StartAsync(CancellationToken token) => Node.StartAsync(_host, token);

    // Observe the activation that the runtime actually chooses. Periodic polls pass null.
    private sealed class ObservedHost(DurableHost host, ConcurrentQueue<(int, int)> forwarded, ConcurrentQueue<int[]> releases)
        : IScopeHost, IScopeCount, INodeLeaseHost, IScopeSetGain, IScopeSetRelease
    {
        public TimeSpan? NodeLease => host.NodeLease;
        public ValueTask CheckScopesAsync(int count, CancellationToken token) => host.CheckScopesAsync(count, token);
        public IScopeHostRun? AttachRuntime() => ((IScopeHost)host).AttachRuntime();
        public ValueTask<ClusterView?> HeartbeatAsync(TimeSpan window, CancellationToken token) => host.HeartbeatAsync(window, token);
        public ValueTask<IReadOnlyCollection<int>> PassAsync(CancellationToken token) => host.PassAsync(token);
        public bool SupportsSetGain => ((IScopeSetGain)host).SupportsSetGain;
        public bool SupportsSetRelease => ((IScopeSetRelease)host).SupportsSetRelease;

        public async ValueTask<IReadOnlyList<IScopeActivation>> ActivateAsync(IReadOnlyList<int> scopes, CancellationToken token)
        {
            var active = await ((IScopeSetGain)host).ActivateAsync(scopes, token);
            return active.Select(scope => new ObservedActivation(scope, forwarded)).ToArray();
        }

        public async ValueTask ReleaseAsync(IReadOnlyList<IScopeActivation> scopes, CancellationToken token)
        {
            var active = scopes.Cast<ObservedActivation>().Select(scope => scope.Inner).ToArray();
            await ((IScopeSetRelease)host).ReleaseAsync(active, token);
            releases.Enqueue(active.Select(scope => scope.Scope).Order().ToArray());
        }

        public async ValueTask<IScopeActivation?> ActivateAsync(int scope, CancellationToken token)
        {
            var active = await host.ActivateAsync(scope, token);
            return active is null ? null : new ObservedActivation(active, forwarded);
        }
    }

    private sealed class ObservedActivation(IScopeActivation inner, ConcurrentQueue<(int, int)> forwarded) : IScopeActivation
    {
        internal IScopeActivation Inner => inner;
        public int Scope => inner.Scope;
        public bool Active => inner.Active;
        public ValueTask<TimeSpan?> RunAsync(CancellationToken token) => inner.RunAsync(token);
        public ValueTask<ScopePass> RunWithAgeAsync(CancellationToken token) => inner.RunWithAgeAsync(token);
        public ValueTask DisposeAsync() => inner.DisposeAsync();

        public async ValueTask WokenAsync(InstanceRef? actor, CancellationToken token)
        {
            await inner.WokenAsync(actor, token);
            if (actor is { } target) forwarded.Enqueue((Scope, target.Partition));
        }
    }
}
