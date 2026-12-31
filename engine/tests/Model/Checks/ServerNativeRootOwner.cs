using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using PublicActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>The owner of one partition of a store, which runs its native workflows.</summary>
internal sealed class ServerNativeRootOwner
{
    private readonly OwnerHost _host;
    internal int Partition { get; }

    private ServerNativeRootOwner(OwnerHost host, int partition) => (_host, Partition) = (host, partition);

    internal static OwnerHost PrepareNode(ComposedStore store, string node, int partitions, WorkflowRegistry registry, DriverOptions options) =>
        OwnerHost.ForNode(node, store.WorkerStore, Adapter(store, registry), partitions, options);

    internal static StoreProbe.BoundOwner Adapter(ComposedStore store, WorkflowRegistry registry)
    {
        var actor = new PublicActor([new NativeExecutionModel(registry, new NativeOptions())]);
        var owner = store.BindWorkerNode(actor, null);
        return store.Adapter(owner, actor);
    }

    internal static async Task<ServerNativeRootOwner> PrepareAsync(ComposedStore store, string node, int partition,
        WorkflowRegistry registry, int pollLimit, CancellationToken cancellationToken, Action<InstanceRef, IReadOnlyList<Message>, long>? onTurn = null,
        TimeSpan? lease = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pollLimit);
        await store.PrepareOwnerAsync(cancellationToken);
        var partitions = await store.WorkerStore.PartitionCountAsync(cancellationToken) ?? throw new InvalidOperationException("The store has no partitions.");
        var worker = new OwnerDriver(node, partition, store.WorkerStore, Adapter(store, registry),
            new DriverOptions { PollLimit = pollLimit, OnTurn = onTurn, Partitions = partitions, Lease = lease ?? Defaults.Lease });
        var prepared = new ServerNativeRootOwner(new OwnerHost([worker]), partition);
        await prepared.HeartbeatAsync(cancellationToken);
        return prepared;
    }

    internal ValueTask<ClusterView?> HeartbeatAsync(CancellationToken stop) => _host.HeartbeatAsync(Defaults.Lease, stop);
    internal ValueTask<OwnerActivation?> TryActivateAsync(CancellationToken stop) => _host.ActivateAsync(Partition, stop);
}
