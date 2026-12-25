using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// Parks a workflow that failed, in the open transaction of <paramref name="db"/>: the workflow keeps its state from before the failure, and the
/// messages that it failed on, until an operator resumes or ends it. A parked workflow also keeps the messages that arrive later.
/// </summary>
internal sealed class ParkWriter(KernelDb db, ActorFoundationDbContext engine, RootParkOpening park)
{
    private readonly string? _failedResult = park.Inputs is [{ FoundationJobResult: true } result] ? ParkStorageId(result) : null;

    /// <summary>False when the workflow or its messages are no longer what it failed on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(KernelDb db, RootParkOpening park, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await new ParkWriter(db, engine, park).TrySaveAsync(token);
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        if (await HeldWorkflow.HoldAsync(db, engine, park.Root, token) is not { } workflow || !IsWhatFailed(workflow.Row)) return false;
        var row = workflow.Row;
        var inbox = new WorkflowInbox(db, engine, row);
        if (park.Opening) await OpenAsync(row, token);
        (row.Revision, row.WriteRevision) = (park.JournalRevision, park.JournalRevision);

        if (!await inbox.KeepAsync(park.Root.Reference, park.Inputs, park.Reason, park.SelfIssuer, token) ||
            park.Publication is { } publication && !await KeepPublicationAsync(publication, token) ||
            !await workflow.TrySaveAsync(token) || !await inbox.ReturnAsync(park.Returned, token)) return false;
        await inbox.ReadAgainAfterParkAsync(token);
        if (park.Reason == ParkKeepReason.Consumed)
            await engine.Set<StoredWait>().Where(wait => wait.Actor == row.Id).ExecuteDeleteAsync(token);
        return park.ChildEffects is null || await park.ChildEffects.BindAsync(db, park.Root.Tenant, token);
    }

    private bool IsWhatFailed(StoredActor row) =>
        row.Revision == park.Expected && row.Suspended == park.Suspended && row.Jobs == park.Jobs && row.NextJobGeneration == park.NextJobGeneration &&
        (park.Opening
            ? row.Status == (int)InstanceStatus.Running && row.ParkAt is null
            : row.Status == (int)InstanceStatus.Faulted && row.ParkAt is not null && row.ParkClearing is null && row.Fault == park.EncodedFault);

    /// <summary>The workflow's jobs go on while it is parked. The park remembers them, and the result that it failed on.</summary>
    private async Task OpenAsync(StoredActor row, CancellationToken token)
    {
        (row.Status, row.Fault, row.ParkAt, row.ParkRevision) = ((int)InstanceStatus.Faulted, park.EncodedFault, db.FencedAt, park.JournalRevision);
        if (_failedResult is not null)
        {
            row.ParkJobResult = _failedResult;
            await engine.Set<ProtectedTimedJobEntity>()
                .Where(job => job.Actor == row.Id && job.InboxScope == RootTimedJobScope && job.Id == _failedResult).ExecuteDeleteAsync(token);
        }
        if (WithoutConsumedJob(park.Jobs, row.Id, _failedResult) is { } jobs &&
            await ReadLiveRootJobAsync(db, row.Id, row.Partition, park.Model, jobs, token) is { } live)
        {
            row.ParkLiveJob = live.Proof;
            await ProtectLiveJobAsync(db, row.Id, row.Partition, live, token);
        }
    }

    /// <summary>Keeps the event that the workflow failed to publish.</summary>
    private async Task<bool> KeepPublicationAsync(RootPublicationPark publication, CancellationToken token)
    {
        var row = await engine.Set<StoredMessage>().SingleOrDefaultAsync(row => row.Id == publication.Input.Id &&
            row.InboxScope == RootPublicEventTicket.Scope && row.Kind == Kinds.Publish && row.Target == park.Root.Actor &&
            row.Partition == park.Root.Partition && row.Seq == publication.Sequence && row.Attempts == publication.Attempts && !row.Done, token);
        if (row is null || !publication.Input.HasIssuedTicket ||
            RootPublicEventTicket.Decode(WorkflowInbox.ToKernel(row)).ToMessage().WithoutTicketAuthority() != publication.Input.WithoutTicketAuthority())
            return false;
        WorkflowInbox.Keep(row, ParkKeepReason.Consumed);
        return true;
    }
}
