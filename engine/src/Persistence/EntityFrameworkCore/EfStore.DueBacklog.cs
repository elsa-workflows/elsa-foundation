using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredPartition = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    internal RootAdmissionPressure? AdmissionPressure { get; init; }

    internal static async Task<RootAdmissionPressure> OpenStandalonePostgresPressureAsync(Func<EngineDb> create, CancellationToken token)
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
        await using var db = create();
        await RefreshAdmissionPressureAsync(db, null, cancellationToken);
    }

    private int? _partitionCount;   // a store's number of partitions never changes

    /// <param name="beat">The owner whose heartbeat this is, with the partitions that it holds and the store's time. Null on a host that only receives requests.</param>
    private async Task RefreshAdmissionPressureAsync(EngineDb db, (string Node, IReadOnlyList<OwnedEpoch> Owned, long Now)? beat, CancellationToken cancellationToken)
    {
        if (AdmissionPressure is not { } pressure) return;
        var depths = await db.Partitions.Where(partition => partition.Backlog >= pressure.Backlog.LowWater)
            .ToDictionaryAsync(partition => partition.Id, partition => partition.Backlog, cancellationToken);
        pressure.Refresh(depths);

        // The owners of this host tell the brake themselves, without the delay of a heartbeat. An owner that died while its host was
        // behind keeps its partitions out of reach until another owner takes them, which is right: nobody works on them until then.
        var local = pressure.Brake.LocalNodes;
        var behind = await db.Partitions.Where(partition => partition.Owner != null && !local.Contains(partition.Owner) &&
                db.Nodes.Any(owner => owner.Id == partition.Owner && owner.LagMs > 0))
            .Select(partition => partition.Id).ToListAsync(cancellationToken);
        _partitionCount ??= await db.Partitions.CountAsync(cancellationToken);
        pressure.Brake.Elsewhere(behind.ToHashSet(), _partitionCount.Value);
        if (beat is not var (node, owned, now)) return;
        var partitions = owned.Select(held => held.Partition).ToArray();
        // A start that an owner lost in a crash may never begin, so it does not count as waiting. The count reads every message that waits
        // in these partitions, through the index of messages that are not done, never the finished ones.
        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        var waiting = await dialect.MessagesByDue(engine).CountAsync(row => partitions.Contains(row.Partition) && !row.Done &&
            row.Kind == Kinds.Start && row.Due <= now && row.Attempts == 0, cancellationToken);
        pressure.Brake.Counted(node, partitions.ToHashSet(), waiting);
    }

    private bool SupportsDueBacklog => _owner is not null && OwnedCommit;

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
        var messages = snapshot.Dialect.MessagesByDue(snapshot.Engine);
        return await snapshot.Engine.Set<StoredPartition>().Where(partition => partitions.Contains(partition.Id))
            .Select(partition => new DueBacklogSample(partition.Id, partition.Backlog, messages
                .Where(row => row.Partition == partition.Id && !row.Done && row.Due <= snapshot.Now).Take(cap).Count()))
            .ToListAsync(token);
    }

    private void RequireDueBacklog()
    {
        if (!SupportsDueBacklog)
            throw new NotSupportedException("The root owner is not configured to sample due backlog.");
    }
}
