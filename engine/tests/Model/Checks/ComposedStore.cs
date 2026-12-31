using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Exercises the host's readers against the same physical store and database factory as the worker.</summary>
internal sealed class ComposedStore(Func<EngineDb> create)
    : StoreProbe(create, WorkflowJournalMapping.Projection, WorkflowContributionMappings.Mappings)
{
    internal ValueTask<IReadOnlyList<JournalRow>> ReadJournalOfAsync(int partition, string instance, long after, CancellationToken cancellationToken = default) =>
        WorkerStore.ReadJournalOfAsync(partition, instance, after, cancellationToken);

    internal SnapshotProbe Snapshot => new(create);
    internal IReadStore Reads => new ReadStore(create);
    internal RootReads OpenRootReads(FoundationReadCursor cursor, int pageSize) =>
        new(Reads, new DeliveryStore(create), cursor, pageSize);
}
