using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore;

internal sealed record ActorSnapshot(DbContext Engine, long Now, IAsyncDisposable? Scope = null) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Scope?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>The tenant's workflow, or null when there is none or it is deleted.</summary>
    internal Task<SnapshotActor?> FindActorAsync(string tenant, string reference, CancellationToken token) => (
        from birth in Engine.Set<RootBirthEntity>()
        join workflow in Engine.Set<InstanceEntity>() on birth.Actor equals workflow.Id
        where birth.Tenant == tenant && birth.Reference == reference && !workflow.Retired
        select new SnapshotActor(workflow.Id, workflow.Partition, workflow.Revision, (InstanceStatus)workflow.Status,
            workflow.TerminalRevision, workflow.TerminalAt, (History)workflow.History, workflow.ParkAt, workflow.ParkRevision)).SingleOrDefaultAsync(token);
}

/// <summary>What the readers of a workflow's messages and history need of its row.</summary>
internal sealed record SnapshotActor(string Id, int Partition, long Revision, InstanceStatus Status, long? TerminalRevision,
    long? TerminalAt, History History, long? ParkAt, long? ParkRevision);
