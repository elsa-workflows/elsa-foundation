using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Actors.Durable;
using Elsa.Actors.Admissions;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public partial class EngineDb
{
    protected override Task<SubscriptionRow[]> NewWaitsAsync(SubscriptionRow[] proposed, CancellationToken token) =>
        RootPublicEventLiveWaits.NewAsync(this, proposed, token);

    protected override Task CaptureWaitsAsync(IReadOnlyList<SubscriptionRow> added, long now, CancellationToken token) =>
        RootPublicEventLiveWaits.CaptureAsync(this, added, now, token);

    protected override Task<string?> ReadBridgeTenantAsync(CancellationToken token) =>
        RootAuthoredStandaloneEvents.ReadTenantAsync(this, token);

    protected override Task<(int Count, long Bytes)> StageMatchesAsync(DbContext context, string tenant, PublicationInfo ticket,
        int available, long bytes, CancellationToken token) =>
        RootEventStarts.StageMatchesAsync((EngineDbContext)context, tenant, ticket, available, bytes, token);

    protected override void CaptureAuthored(DbContext context, string tenant, string reference, int partition, PublicationInfo ticket) =>
        RootAuthoredStandaloneEvents.Capture((EngineDbContext)context, tenant, reference, partition, ticket);

    protected override Task<bool> MarkDeadLetterAsync(DbContext context, PublicationInfo ticket, CancellationToken token) =>
        ticket.MarkDeadLetterAsync((EngineDbContext)context, token);

    protected override Task DiscardMatchesAsync(DbContext context, string occurrence, CancellationToken token) =>
        RootEventStarts.DiscardStagedMatchesAsync((EngineDbContext)context, occurrence, token);

    /// <summary>Keeps the event of a workflow, which its ticket carried until now. The pages follow, so this is never the last step.</summary>
    protected override bool KeepAuthored(DbContext context, PublicationInfo ticket)
    {
        var engine = (EngineDbContext)context;
        var author = ticket.Author!;
        var accepted = author.AcceptedAt!.Value;
        RootPublicEventPublications.Add(engine, author.Tenant, ticket.QualifiedKey, ticket.EventId, ticket.Occurrence, ticket.Incarnation, ticket.Occurrence,
            RootAdmissionWire.DecodePayload(ticket.Payload.Text, ticket.Payload.Escaped), accepted, receiptUntil: null, checked(accepted + author.KeepFor));
        engine.Add(ticket.NewDispatch());
        return false;
    }

    /// <summary>Delivers the event to the next workflows: first to those that wait for it, then to those that it starts. True when it reached all.</summary>
    protected override async Task<bool> DeliverPageAsync(DbContext context, PublicationInfo ticket, CancellationToken token)
    {
        var engine = (EngineDbContext)context;
        var (dispatch, publication) = await ticket.PendingDispatch(engine)
            .Join(engine.Set<EventPublicationEntity>(), row => row.Occurrence, row => row.Occurrence, (dispatch, publication) => new { dispatch, publication })
            .SingleOrDefaultAsync(token) is { } work ? (work.dispatch, work.publication) : throw PublicationShape();
        if (publication.Key != ticket.QualifiedKey || DurableKeyJson.Read<string>(publication.EventId) != ticket.EventId) throw PublicationShape();
        if (!dispatch.LiveComplete) await EventPages.DeliverAsync(this, engine, publication, dispatch, token);
        else
        {
            if (await RootEventStarts.DispatchStagedPageAsync(engine, publication, outside: ticket.Author is null, token))
                dispatch.Status = (int)Contract.PublicationStatus.Matched;
            await engine.SaveChangesAsync(token);
        }
        return dispatch.Status == (int)Contract.PublicationStatus.Matched;
    }
    private static StoreException PublicationShape() => new(Failure.Definite,
        "A public Event publication page requires its exact issued ticket, sequence, trial and partition fence.");
}
