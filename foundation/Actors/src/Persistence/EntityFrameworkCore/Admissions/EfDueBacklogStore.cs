using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;
using StoredPartition = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.PartitionEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Admissions;

/// <summary>
/// How much is due in a partition's inbox (fairness-and-backpressure.md): the figure that its owner last published, and a count
/// of the due messages up to a cap, at the time of the database.
/// </summary>
/// <param name="create">Opens the store.</param>
/// <param name="dialect">The database's dialect, found once for the whole store.</param>
/// <param name="ownerBound">Whether the store is bound to an owner. Only an owner's store measures.</param>
internal sealed class EfDueBacklogStore(Func<ActorDb> create, Lazy<EngineDialect> dialect, bool ownerBound) : IDueBacklogStore
{
    private EngineDialect Database => dialect.Value;

    public bool MeasuresDueBacklog => ownerBound;

    public async ValueTask<int> ReadPublishedDueBacklogAsync(int partition, CancellationToken cancellationToken)
    {
        await using var db = create();
        RequireDueBacklog();
        await using var pinned = await Database.BeginHoldingFormatAsync(db, readOnly: true, cancellationToken);
        return await db.Partitions.Where(row => row.Id == partition).Select(row => row.Backlog).SingleAsync(cancellationToken);
    }

    public async ValueTask<int> CountDueBacklogAsync(int partition, int cap, CancellationToken cancellationToken) =>
        (await SampleAsync([partition], cap, cancellationToken)).Single().Estimate;

    public async ValueTask<IReadOnlyList<DueBacklogSample>> SampleDueBacklogAsync(IReadOnlyList<DueBacklogRead> reads,
        int cap, CancellationToken cancellationToken)
    {
        var published = reads.Where(read => read.ReadPublished).Select(read => read.Partition).ToHashSet();
        var samples = await SampleAsync([.. reads.Select(read => read.Partition)], cap, cancellationToken);
        return [.. samples.Select(sample => published.Contains(sample.Partition) ? sample : sample with { Published = null })];
    }

    // Everything that is due counts, also what the poll leaves out because its workflow does not take it now.
    private async Task<List<DueBacklogSample>> SampleAsync(int[] partitions, int cap, CancellationToken token)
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
        if (!MeasuresDueBacklog)
            throw new NotSupportedException("The root owner is not configured to sample due backlog.");
    }
}
