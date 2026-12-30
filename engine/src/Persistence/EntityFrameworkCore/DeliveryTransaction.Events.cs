using Elsa.Workflows.Engine.Actors;
using Elsa.Actors.Partitions;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using PublicationStatus = Elsa.Actors.Core.PublicationStatus;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryTransaction
{
    public Task LockEventKeysAsync(IReadOnlyCollection<string> keys, CancellationToken token) => store.LockEventPublicationAsync([.. keys], token);

    public Task<IReadOnlyList<EventWait>> HoldEventWaitsAsync(string tenant, string key, string eventId, int limit, CancellationToken token) =>
        EventWaits.HoldAsync(store.Db, store.Engine, tenant, key, eventId, after: null, limit, token);

    public async Task<EventReceipt?> FindEventReceiptAsync(string tenant, string key, string eventId, CancellationToken token)
    {
        var dispatches = store.Engine.Set<EventDispatchEntity>();
        var receipt = await Receipts(tenant, key, eventId).Select(row => new
        {
            row.EventId, row.Incarnation, Until = row.ReceiptUntil!.Value,
            Status = dispatches.Where(dispatch => dispatch.Occurrence == row.Occurrence).Select(dispatch => (int?)dispatch.Status).FirstOrDefault()
        }).SingleOrDefaultAsync(token);
        // An event that its publisher delivered itself has no dispatch.
        return receipt is null ? null : new(DurableKeyJson.Read<string>(receipt.EventId), Guid.ParseExact(receipt.Incarnation, "N"), receipt.Until,
            (PublicationStatus?)receipt.Status ?? PublicationStatus.Matched);
    }

    public Task EndEventReceiptAsync(string tenant, string key, string eventId, CancellationToken token) =>
        Receipts(tenant, key, eventId).ExecuteUpdateAsync(set => set.SetProperty(row => row.ReceiptUntil, (long?)null), token);

    public Task<(int Count, long Bytes)> MeasureEventStartsAsync(string tenant, string key, int limit, CancellationToken token) =>
        RootEventStarts.MeasureMatchesAsync(store.Engine, tenant, key, limit, token);

    public async Task KeepEventAsync(NewEvent published, InstanceRef publisher, bool starts, CancellationToken token)
    {
        if (starts) await RootEventStarts.StageMatchesAsync(store.Engine, published.Tenant, published.Key, published.Occurrence, token);
        Add(published);
        var ticket = new PublicationInfo(EventAdmission.TicketOf(published), publisher, published.Key, published.Id,
            published.Incarnation, published.Occurrence, null, false, default);
        store.Engine.Add(ticket.NewDispatch());
        await store.EnqueuePublicationAsync(ticket, published.ReceiptUntil, token);
    }

    public Task DeliverEventAsync(NewEvent published, IReadOnlyList<InboxRow> deliveries, CancellationToken token)
    {
        Add(published);
        return DeliverAsync(deliveries, token);
    }

    public Task<DeliveredWaits?> FindDeliveredWaitsAsync(string tenant, string operation, CancellationToken token) =>
        store.Engine.Set<PreparedWaitReceiptEntity>().Where(row => row.Tenant == tenant && row.Operation == operation)
            .Select(row => new DeliveredWaits(row.Request, new(row.Cohort, row.Count))).SingleOrDefaultAsync(token);

    public Task DeliverWaitsAsync(string tenant, string operation, DeliveredWaits delivered, IReadOnlyList<InboxRow> deliveries, CancellationToken token)
    {
        store.Engine.Add(new PreparedWaitReceiptEntity
        {
            Tenant = tenant, Operation = operation, Request = delivered.Request, Cohort = delivered.Receipt.CohortDigest, Count = delivered.Receipt.Count
        });
        return DeliverAsync(deliveries, token);
    }

    private IQueryable<EventPublicationEntity> Receipts(string tenant, string key, string eventId)
    {
        var operation = FoundationRootCreator.OperationDigest(eventId);
        return store.Engine.Set<EventPublicationEntity>()
            .Where(row => row.Tenant == tenant && row.Key == key && row.Operation == operation && row.ReceiptUntil != null);
    }

    private void Add(NewEvent published) => RootPublicEventPublications.Add(store.Engine, published.Tenant, published.Key, published.Id,
        FoundationRootCreator.OperationDigest(published.Id), published.Incarnation, published.Occurrence, published.Payload, published.PublishedAt,
        published.ReceiptUntil, published.KeepUntil);
}
