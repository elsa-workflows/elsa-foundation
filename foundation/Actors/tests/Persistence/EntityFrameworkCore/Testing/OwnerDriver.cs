using Elsa.Actors.Nodes;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using ActorType = Elsa.Actors.Core.IActorType;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public sealed record DriverOptions
{
    internal WorkerOptions Options { get; private set; } = new();
    public TimeSpan Lease { get => Options.Lease; init => Options = Options with { Lease = value }; }
    public TimeSpan Horizon { get => Options.Horizon; init => Options = Options with { Horizon = value }; }
    public int Partitions { init => Options = Options with { Partitions = value }; }
    public int PassTurnBudget { init => Options = Options with { PassTurnBudget = value }; }
    public int PollLimit { get => Options.PollLimit; init => Options = Options with { PollLimit = value }; }
    public int MaxBatch { get => Options.MaxBatch; init => Options = Options with { MaxBatch = value }; }
    public int MaxAttempts { get => Options.MaxAttempts; init => Options = Options with { MaxAttempts = value }; }
    public TimeSpan ShortWait { init => Options = Options with { ShortWait = value }; }
    public RootAdmissionPressure? Pressure { init => Options = Options with { Backlog = value?.Backlog }; }
    public IReplyTransport? Transport { init => Options = Options with { Transport = value }; }
    public Func<long> Monotonic { init => Options = Options with { Monotonic = value }; }
    public Action<TurnCommit, object?, Message?>? OnPreparedCheckpoint { init => Options = Options with { OnPreparedCheckpoint = value }; }
    public Action<InstanceRef, IReadOnlyList<Message>, long>? OnTurn { init => Options = Options with { OnTurn = value }; }
    public Action<string, long>? OnKeptInMemory { init => Options = Options with { OnKeptInMemory = value }; }
    public Action<Stored>? OnObservedDelivery { init => Options = Options with { OnObservedDelivery = value }; }
}

public class OwnerActivation : IAsyncDisposable
{
    private readonly IScopeActivation _activation;
    internal OwnerActivation(IScopeActivation activation) => _activation = activation;
    public bool Active => _activation.Active;
    public int Scope => _activation.Scope;
    public ValueTask<TimeSpan?> RunAsync(CancellationToken token = default) => _activation.RunAsync(token);
    public ValueTask WokenAsync(InstanceRef? actor, CancellationToken token = default) => _activation.WokenAsync(actor, token);
    public ValueTask DisposeAsync() => _activation.DisposeAsync();
}

/// <summary>Drives a physical worker or a worker over an intercepted store. The owner still enters through its real lease.</summary>
public sealed class OwnerDriver : OwnerActivation
{
    public static Type WorkerType => typeof(Worker);
    public static bool LostOwnership(Exception? error) => error is ScopeOwnershipLostException;
    internal Worker Worker { get; }
    internal OwnerDriver(Worker worker) : base(worker) => Worker = worker;

    public OwnerDriver(string node, int partition, IWorkerStore store, StoreProbe.BoundOwner actor, DriverOptions? options = null)
        : this(new Worker(node, partition, store, actor.Adapter, options?.Options)) { }
    public OwnerDriver(string node, IReadOnlyCollection<int> partitions, IWorkerStore store, StoreProbe.BoundOwner actor, DriverOptions? options = null)
        : this(new Worker(node, partitions, store, actor.Adapter, options?.Options)) { }

    public static OwnerDriver ForNode(string node, IWorkerStore store, StoreProbe.BoundOwner actor, DriverOptions? options = null) =>
        new(Worker.ForNode(node, store, actor.Adapter, options?.Options));

    public bool Owns => Worker.Owns;
    public string Node => Worker.Node;
    public long Epoch => Worker.Epoch;
    public long Position => Worker.Position;
    public long PositionOf(int partition) => Worker.PositionOf(partition);
    public TimeSpan Lease => Worker.Lease;
    public int InboxCountOf(string instance) => Worker.InboxCountOf(instance);
    public IReadOnlyList<PartitionFence> Fences => Worker.Fences;
    public IEnumerable<(string Id, InstanceRow? Row, string? State, bool Busy)> Instances => Worker.Instances;
    public bool Holds(int partition) => Worker.Holds(partition);
    public Task FlushAsync(CancellationToken token = default) => Worker.FlushAsync(token);
    public Task PollAsync(CancellationToken token = default) => Worker.PollAsync(token);
    public Task<bool> GainAsync(int partition, CancellationToken token = default) => Worker.GainAsync(partition, token);
    public Task GainSetAsync(IReadOnlyList<int> partitions, CancellationToken token) => Worker.GainSetAsync(partitions, token);
    public Task ReleaseAsync(CancellationToken token = default) => Worker.ReleaseAsync(token);
    public IAsyncDisposable StartJobs(StoreProbe store, StoreProbe.BoundOwner adapter, string tenant, ActorType actor, int partitions = 1) =>
        RunningJobs.Run(store.Physical, Worker, (ActorAdapter)adapter.Adapter, tenant, actor, partitions);
}

public sealed class OwnerHost
{
    private readonly DurableHost _host;
    private readonly OwnerDriver[] _owners;

    public OwnerHost(OwnerDriver[] owners)
    {
        _owners = owners;
        _host = new DurableHost(owners.Select(owner => owner.Worker));
    }

    private OwnerHost(DurableHost host) => (_host, _owners) = (host, []);

    public static OwnerHost ForNode(string node, IWorkerStore store, StoreProbe.BoundOwner actor, int partitions, DriverOptions options) =>
        new(DurableHost.ForNode(node, store, actor.Adapter, partitions, options.Options));

    public ValueTask<ClusterView?> HeartbeatAsync(TimeSpan window, CancellationToken token) => _host.HeartbeatAsync(window, token);
    public async ValueTask<OwnerActivation?> ActivateAsync(int scope, CancellationToken token = default)
    {
        var active = await _host.ActivateAsync(scope, token);
        if (active is null) return null;
        return _owners.FirstOrDefault(owner => ReferenceEquals(owner.Worker, active)) is { } driver
            ? driver : new OwnerActivation(active);
    }

    public RuntimeNode CreateRuntime(string node, IWorkerStore store, int partitions, LoopOptions options) => new(node, store, partitions, options);
    public ValueTask StartAsync(RuntimeNode node, CancellationToken token) => node.StartAsync(_host, token);
}
