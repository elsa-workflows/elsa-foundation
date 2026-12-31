using Microsoft.EntityFrameworkCore;
using StoredPartition = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.PartitionEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private bool SupportsDueBacklog => _owner is not null;

    bool IDueBacklogStore.MeasuresDueBacklog => SupportsDueBacklog;

    async ValueTask<int> IDueBacklogStore.ReadPublishedDueBacklogAsync(int partition, CancellationToken cancellationToken)
    {
        await using var db = create();
        RequireDueBacklog();
        await using var pinned = await Database.BeginHoldingFormatAsync(db, readOnly: true, cancellationToken);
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
