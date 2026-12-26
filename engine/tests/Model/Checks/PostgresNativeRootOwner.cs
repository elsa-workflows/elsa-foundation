using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.InMemory;
using PublicActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>The owner of one partition of a PostgreSQL store, which runs its native workflows.</summary>
internal sealed class PostgresNativeRootOwner
{
    private readonly DurableHost _host;
    internal int Partition { get; }

    private PostgresNativeRootOwner(DurableHost host, int partition) => (_host, Partition) = (host, partition);

    internal static DurableHost PrepareNode(EfStore store, string node, int partitions, WorkflowRegistry registry, WorkerOptions options)
    {
        var owner = store.BindWorkerNode();
        return DurableHost.ForNode(node, store, Adapter(store, owner, registry), partitions, options);
    }

    internal static ActorAdapter Adapter(EfStore store, EfStore.OwnerBinding owner, WorkflowRegistry registry) =>
        new(store.WorkerHeaders(owner), new PublicActor([new NativeExecutionModel(registry, new NativeOptions())]), store.RootSelfIssuer, store.RootJobHandle,
            store.ReadRootTimedJobPublicationTimeAsync,
            rootHeldReplies: store.RootSelfIssuer is not null, rootTerminalOutputLimit: store.RootSelfIssuer is null ? 0 : EfStore.RootContentBytes);

    internal static async Task<PostgresNativeRootOwner> PrepareAsync(EfStore store, string node, int partition,
        WorkflowRegistry registry, int pollLimit, CancellationToken cancellationToken, Action<InstanceRef, IReadOnlyList<Message>, long>? onTurn = null,
        TimeSpan? lease = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pollLimit);
        await store.PrepareOwnerAsync(cancellationToken);
        var partitions = await store.PartitionCountAsync(cancellationToken) ?? throw new InvalidOperationException("The store has no partitions.");
        var worker = new Worker(node, partition, store, Adapter(store, store.BindWorkerNode(), registry),
            new WorkerOptions { PollLimit = pollLimit, OnTurn = onTurn, Partitions = partitions, Lease = lease ?? Defaults.Lease });
        var prepared = new PostgresNativeRootOwner(new DurableHost([worker]), partition);
        await prepared.HeartbeatAsync(cancellationToken);
        return prepared;
    }

    internal ValueTask<ClusterView?> HeartbeatAsync(CancellationToken stop) => _host.HeartbeatAsync(Defaults.Lease, stop);
    internal ValueTask<IScopeActivation?> TryActivateAsync(CancellationToken stop) => _host.ActivateAsync(Partition, stop);
}
