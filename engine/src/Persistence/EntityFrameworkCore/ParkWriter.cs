using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Parks a workflow that failed, in the open transaction of <paramref name="db"/>: the workflow keeps its state from before the failure, and the
/// messages that it failed on, until an operator resumes or ends it. A parked workflow also keeps the messages that arrive later.
/// </summary>
internal sealed class ParkWriter(EngineDb db, EngineDbContext engine, RootParkOpening park)
{
    /// <summary>False when the workflow or its messages are no longer what it failed on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(EngineDb db, RootParkOpening park, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await new ParkWriter(db, engine, park).TrySaveAsync(token);
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        if (await HeldWorkflow.HoldAsync(db, engine, park.Root, token) is not { } workflow || !IsWhatFailed(workflow.Row)) return false;
        var row = workflow.Row;
        var inbox = new WorkflowInbox(db, engine, row);
        if (park.Opening) Open(row);
        (row.Revision, row.WriteRevision) = (park.JournalRevision, park.JournalRevision);

        if (!await inbox.KeepAsync(park.Root.Reference, park.Inputs, park.Reason, park.SelfIssuer, token) ||
            park.Publication is { } publication && !await KeepPublicationAsync(publication, token) ||
            !await workflow.TrySaveAsync(token) || !await inbox.ReturnAsync(park.Returned, token)) return false;
        await inbox.ReadAgainAfterParkAsync(token);
        if (park.Reason == ParkKeepReason.Consumed)
            await engine.Set<StoredWait>().Where(wait => wait.Actor == row.Id).ExecuteDeleteAsync(token);
        return await ChildWriter.TrySaveAsync(db, engine, park.Root.Tenant, park.ChildEffects, token);
    }

    private bool IsWhatFailed(StoredActor row) =>
        row.Revision == park.Expected && row.Suspended == park.Suspended && row.Jobs == park.Jobs && row.NextJobGeneration == park.NextJobGeneration &&
        (park.Opening
            ? row.Status == (int)InstanceStatus.Running && row.ParkAt is null
            : row.Status == (int)InstanceStatus.Faulted && row.ParkAt is not null && row.ParkClearing is null && row.Fault == park.EncodedFault);

    /// <summary>The workflow's jobs go on while it is parked. The park remembers the job result that the workflow failed on.</summary>
    private void Open(StoredActor row)
    {
        (row.Status, row.Fault, row.ParkAt, row.ParkRevision) = ((int)InstanceStatus.Faulted, park.EncodedFault, db.FencedAt, park.JournalRevision);
        if (park.Inputs is [{ FoundationJobResult: true } result]) row.ParkJobResult = ParkStorageId(result);
    }

    /// <summary>Keeps the event that the workflow failed to publish.</summary>
    private async Task<bool> KeepPublicationAsync(RootPublicationPark publication, CancellationToken token)
    {
        var row = await engine.Set<StoredMessage>().SingleOrDefaultAsync(row => row.Id == publication.Input.Id &&
            row.InboxScope == RootPublicEventTicket.Scope && row.Kind == Kinds.Publish && row.Target == park.Root.Actor &&
            row.Partition == park.Root.Partition && row.Seq == publication.Attempt.Sequence && row.Attempts == publication.Attempt.Attempts && !row.Done, token);
        if (row is null || !publication.Input.HasIssuedTicket ||
            RootPublicEventTicket.Decode(WorkflowInbox.ToEngine(row)).ToMessage().WithoutTicketAuthority() != publication.Input.WithoutTicketAuthority())
            return false;
        WorkflowInbox.Keep(row, ParkKeepReason.Consumed);
        return true;
    }
}
