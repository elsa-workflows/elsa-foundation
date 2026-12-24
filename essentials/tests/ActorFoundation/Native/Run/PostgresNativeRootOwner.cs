using Kernel.EntityFramework;
using Kernel.Foundation.InMemory;
using PublicActor = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.Run;

/// <summary>A fixed Embedded activation for public Native roots on one partition in the PostgreSQL Core Preview.</summary>
internal sealed class PostgresNativeRootOwner
{
    private readonly DurableHost _host;
    internal int Partition { get; }
    // A plain owner runs on the direct store of the simulations, which has no jobs, children or self-sends for these roots.

    private PostgresNativeRootOwner(DurableHost host, int partition) => (_host, Partition) = (host, partition);

    internal static Task<PostgresNativeRootOwner> PrepareAsync(EfStore store, string node, string tenant, string reference,
        WorkflowRegistry registry, CancellationToken cancellationToken, Action<InstanceRef, IReadOnlyList<Message>, long>? onTurn = null, bool plain = false)
        => PrepareAsync(store, node, [(tenant, reference)], registry, cancellationToken, onTurn, plain);

    internal static async Task<PostgresNativeRootOwner> PrepareAsync(EfStore store, string node,
        IReadOnlyList<(string Tenant, string Reference)> requested, WorkflowRegistry registry, CancellationToken cancellationToken,
        Action<InstanceRef, IReadOnlyList<Message>, long>? onTurn = null, bool plain = false)
    {
        if (!plain) await ProductStore.EnableOwnerAsync(store, cancellationToken);
        var root = await store.BindWorkerRootsAsync(requested, cancellationToken);
        return await PrepareAsync(store, node, root, registry, requested.Count, cancellationToken, onTurn, 1);
    }

    internal static DurableHost PrepareNode(EfStore store, string node, int partitions, WorkflowRegistry registry, WorkerOptions options)
    {
        var roots = store.BindWorkerNode();
        return DurableHost.ForNode(node, store, Adapter(store, roots, registry), partitions, options);
    }

    internal static ActorAdapter Adapter(EfStore store, EfStore.WorkerRoots roots, WorkflowRegistry registry) =>
        new(store.WorkerHeaders(roots), new PublicActor([new NativeExecutionModel(registry)]), store.RootSelfIssuer, store.RootJobHandle,
            store.RootTimedJobSettlementEnabled ? store.ReadRootTimedJobPublicationTimeAsync : null,
            rootHeldReplies: store.RootSelfIssuer is not null, rootTerminalOutputLimit: store.RootSelfIssuer is null ? 0 : EfStore.RootContentBytes);

    internal static async Task<PostgresNativeRootOwner> PreparePartitionAsync(EfStore store, string node, int partition,
        WorkflowRegistry registry, int pollLimit, CancellationToken cancellationToken, Action<InstanceRef, IReadOnlyList<Message>, long>? onTurn = null, bool plain = false,
        TimeSpan? lease = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pollLimit);
        if (!plain) await ProductStore.EnableOwnerAsync(store, cancellationToken);
        var (scope, count) = await store.BindWorkerPartitionAsync(partition, cancellationToken);
        return await PrepareAsync(store, node, scope, registry, pollLimit, cancellationToken, onTurn, count, lease);
    }

    private static async Task<PostgresNativeRootOwner> PrepareAsync(EfStore store, string node, EfStore.WorkerRoots root,
        WorkflowRegistry registry, int pollLimit, CancellationToken cancellationToken, Action<InstanceRef, IReadOnlyList<Message>, long>? onTurn, int partitions,
        TimeSpan? lease = null)
    {
        var adapter = Adapter(store, root, registry);
        var worker = new Worker(node, root.Partition, store, adapter, new WorkerOptions { PollLimit = pollLimit, OnTurn = onTurn, Partitions = partitions, Lease = lease ?? Defaults.Lease });
        var host = new DurableHost([worker]);
        var prepared = new PostgresNativeRootOwner(host, root.Partition);
        await prepared.HeartbeatAsync(cancellationToken);
        return prepared;
    }

    internal ValueTask<Cluster?> HeartbeatAsync(CancellationToken stop) => _host.HeartbeatAsync(Defaults.Lease, stop);
    internal ValueTask<IScopeActivation?> TryActivateAsync(CancellationToken stop) => _host.ActivateAsync(Partition, stop);

    internal static async Task<IScopeActivation> ActivateAsync(EfStore store, string node, string tenant, string reference,
        WorkflowRegistry registry, CancellationToken cancellationToken = default, bool plain = false)
    {
        var prepared = await PrepareAsync(store, node, tenant, reference, registry, cancellationToken, plain: plain);
        return await prepared.TryActivateAsync(cancellationToken) ?? throw new InvalidOperationException("The partition is already owned.");
    }
}
