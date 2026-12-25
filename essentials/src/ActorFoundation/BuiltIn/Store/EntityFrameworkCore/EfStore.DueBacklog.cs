using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredNode = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.NodeEntity;
using StoredPartition = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal RootAdmissionPressure? AdmissionPressure { get; init; }

    internal static async Task<RootAdmissionPressure> OpenStandalonePostgresPressureAsync(Func<KernelDb> create, CancellationToken token)
    {
        var pressure = RootAdmissionPressure.CreateDefault();
        var store = new EfStore(create, postgres: true) { AdmissionPressure = pressure };
        await store.PrimeAdmissionPressureAsync(token);
        pressure.RefreshOnDemand(store.PrimeAdmissionPressureAsync);
        return pressure;
    }

    internal async Task PrimeAdmissionPressureAsync(CancellationToken cancellationToken)
    {
        if (AdmissionPressure is null) return;
        await using var snapshot = await StoreSnapshot.OpenAsync(create, cancellationToken);
        var nodes = await snapshot.Engine.Set<StoredNode>().CountAsync(node => node.LeaseUntil >= snapshot.Now, cancellationToken);
        await RefreshAdmissionPressureAsync(snapshot.Db, nodes, cancellationToken);
    }

    private async Task RefreshAdmissionPressureAsync(KernelDb db, int nodes, CancellationToken cancellationToken)
    {
        if (AdmissionPressure is not { } pressure) return;
        var depths = await db.Partitions.Where(partition => partition.Backlog >= pressure.Backlog.LowWater)
            .ToDictionaryAsync(partition => partition.Id, partition => partition.Backlog, cancellationToken);
        pressure.Refresh(depths, nodes);
    }

    private bool SupportsDueBacklog => _ordinaryRoots is not null && OwnedCommit;

    bool IDueBacklogStore.MeasuresDueBacklog => SupportsDueBacklog;

    async ValueTask<int> IDueBacklogStore.ReadPublishedDueBacklogAsync(int partition, CancellationToken cancellationToken)
    {
        await using var db = create();
        RequireDueBacklog();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        return await db.Partitions.Where(row => row.Id == partition).Select(row => row.Backlog).SingleAsync(cancellationToken);
    }

    async ValueTask<int> IDueBacklogStore.CountDueBacklogAsync(int partition, int cap, CancellationToken cancellationToken) =>
        (await SampleDueBacklogAsync([partition], cap, cancellationToken)).Single().Estimate;

    async ValueTask<IReadOnlyList<DueBacklogSample>> IDueBacklogStore.SampleDueBacklogAsync(IReadOnlyList<DueBacklogRead> reads,
        int cap, CancellationToken cancellationToken)
    {
        var published = reads.Where(read => read.ReadPublished).Select(read => read.Partition).ToHashSet();
        var samples = await SampleDueBacklogAsync([.. reads.Select(read => read.Partition)], cap, cancellationToken);
        return [.. samples.Select(sample => published.Contains(sample.Partition) ? sample : sample with { Published = null })];
    }

    // Everything that is due counts, also what the poll leaves out because its workflow does not take it now.
    private async Task<List<DueBacklogSample>> SampleDueBacklogAsync(int[] partitions, int cap, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cap);
        RequireDueBacklog();
        if (partitions.Length == 0) return [];
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.Engine.Set<StoredPartition>().Where(partition => partitions.Contains(partition.Id))
            .Select(partition => new DueBacklogSample(partition.Id, partition.Backlog, snapshot.Engine.Set<StoredMessage>()
                .Where(row => row.Partition == partition.Id && !row.Done && row.Due <= snapshot.Now).Take(cap).Count()))
            .ToListAsync(token);
    }

    private void RequireDueBacklog()
    {
        if (!SupportsDueBacklog)
            throw new NotSupportedException("The root owner is not configured to sample due backlog.");
    }
}
