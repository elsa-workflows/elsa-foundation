using Elsa.Actors.Nodes;
using Elsa.Actors.Partitions;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Simulation;

/// <summary>Starts a node on one in-memory partition using either real jobs or a controlled slow shutdown.</summary>
public class LifetimeScopes
{
    private readonly IScopeHost _host;
    internal LifetimeScopes(IScopeHost host) => _host = host;

    public static RuntimeNode Node(string node, InMemoryFixture store, int partitions, LoopOptions options,
        Func<CancellationToken, Task>? beside = null, Func<CancellationToken, Task>? beforeRelease = null, Action<Exception>? onFault = null) =>
        new(node, store.Physical, partitions, options, beside: beside, beforeRelease: beforeRelease, onFault: onFault);

    public static LifetimeScopes Jobs(string node, InMemoryFixture store, ActorCore.IActorType job) =>
        new(DurableHost.ForNode(node, store.Store, new ActorAdapter(store.Physical, job), 1,
            new WorkerOptions { Partitions = 1, JobScheduler = TaskScheduler.Default }));

    public async Task StartAsync(RuntimeNode node, CancellationToken token)
    {
        await node.StartAsync(_host, token);
        while (!node.Runtime.Owns(0)) await Task.Delay(10, token);
    }
}

public sealed class SlowReleaseScopes : LifetimeScopes
{
    private readonly SlowHost _slow;
    public SlowReleaseScopes() : this(new SlowHost()) { }
    private SlowReleaseScopes(SlowHost slow) : base(slow) => _slow = slow;
    public InvalidOperationException Fault => _slow.Fault;
    public TaskCompletionSource Releasing => _slow.Releasing;
    public TaskCompletionSource Finish => _slow.Finish;

    internal sealed class SlowHost : Elsa.Actors.Partitions.IScopeHost
    {
        internal InvalidOperationException Fault { get; } = new("injected release fault after the kill");
        internal TaskCompletionSource Releasing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<Elsa.Actors.Partitions.IScopeActivation?> ActivateAsync(int scope, CancellationToken cancellationToken = default) =>
            new(new SlowScope(this, scope));

        private sealed class SlowScope(SlowHost host, int scope) : Elsa.Actors.Partitions.IScopeActivation
        {
            public int Scope => scope;
            public bool Active { get; private set; } = true;
            public ValueTask WokenAsync(Elsa.Actors.Addressing.InstanceRef? actor, CancellationToken cancellationToken = default) => default;
            public ValueTask<TimeSpan?> RunAsync(CancellationToken cancellationToken = default) => new(TimeSpan.FromMilliseconds(50));
            public async ValueTask DisposeAsync()
            {
                host.Releasing.TrySetResult();
                await host.Finish.Task;
                Active = false;
                throw host.Fault;
            }
        }
    }
}
