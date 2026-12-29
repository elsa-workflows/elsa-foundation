using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using PublicActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>The owner of one partition of a store, which runs its native workflows.</summary>
internal sealed class ServerNativeRootOwner
{
    private readonly DurableHost _host;
    internal int Partition { get; }

    private ServerNativeRootOwner(DurableHost host, int partition) => (_host, Partition) = (host, partition);

    internal static DurableHost PrepareNode(EfStore store, string node, int partitions, WorkflowRegistry registry, WorkerOptions options) =>
        DurableHost.ForNode(node, store, Adapter(store, registry), partitions, options);

    internal static ActorAdapter Adapter(EfStore store, WorkflowRegistry registry)
    {
        var actor = new PublicActor([new NativeExecutionModel(registry, new NativeOptions())]);
        var owner = store.BindWorkerNode(actor, null);
        return new(store.WorkerHeaders(owner), actor, store.RootSelfIssuer, store.RootJobHandle,
            store.ReadRootTimedJobPublicationTimeAsync,
            rootHeldReplies: store.RootSelfIssuer is not null, supported: WorkflowContributions.Supported);
    }

    internal static async Task<ServerNativeRootOwner> PrepareAsync(EfStore store, string node, int partition,
        WorkflowRegistry registry, int pollLimit, CancellationToken cancellationToken, Action<InstanceRef, IReadOnlyList<Message>, long>? onTurn = null,
        TimeSpan? lease = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pollLimit);
        await store.PrepareOwnerAsync(cancellationToken);
        var partitions = await store.PartitionCountAsync(cancellationToken) ?? throw new InvalidOperationException("The store has no partitions.");
        var worker = new Worker(node, partition, store, Adapter(store, registry),
            new WorkerOptions { PollLimit = pollLimit, OnTurn = onTurn, Partitions = partitions, Lease = lease ?? Defaults.Lease });
        var prepared = new ServerNativeRootOwner(new DurableHost([worker]), partition);
        await prepared.HeartbeatAsync(cancellationToken);
        return prepared;
    }

    internal ValueTask<ClusterView?> HeartbeatAsync(CancellationToken stop) => _host.HeartbeatAsync(Defaults.Lease, stop);
    internal ValueTask<IScopeActivation?> TryActivateAsync(CancellationToken stop) => _host.ActivateAsync(Partition, stop);
}
