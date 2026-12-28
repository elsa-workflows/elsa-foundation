using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using PublicationStatus = Elsa.Actors.Core.PublicationStatus;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryTransaction
{
    public Task<WaitBehind?> FindWaitBehindAsync(CancellationToken token) =>
        store.Engine.Set<StoredWait>().Where(wait => wait.CatchThrough != null)
            .OrderBy(wait => wait.Key).ThenBy(wait => wait.Actor).ThenBy(wait => wait.Wait)
            .Select(wait => new WaitBehind(wait.Key, wait.Actor, wait.Wait, wait.Registration!)).FirstOrDefaultAsync(token);

    public async Task<UnseenEvents?> HoldWaitBehindAsync(WaitBehind wait, CancellationToken token)
    {
        // The workflow is held first, so that it cannot end or stop waiting meanwhile.
        var workflow = await store.Dialect.HoldShared<StoredActor>(store.Engine, "\"Id\" = {0}", wait.Actor).Select(row => new
        {
            row.Partition, row.Reference, Runs = row.Status == (int)InstanceStatus.Running && !row.Retired && row.ParkAt == null
        }).SingleOrDefaultAsync(token);
        var row = await Find(wait).AsNoTracking().SingleOrDefaultAsync(token);
        if (row is not { Tenant: { } tenant, CatchAfter: { } after, CatchThrough: { } through, RetainFrom: { } retainFrom }) return null;
        return new(tenant, wait.Key, after, through, retainFrom,
            workflow is { Runs: true, Reference: { } reference } ? new(wait.Actor, wait.Wait, workflow.Partition, reference) : null);
    }

    public async Task<(KeptEvent? Event, long Seen)> FindUnseenEventAsync(UnseenEvents unseen, CancellationToken token)
    {
        var publications = store.Engine.Set<EventPublicationEntity>().AsNoTracking();
        // The contents can be large, so they stay behind.
        var page = await publications
            .Where(row => row.Tenant == unseen.Tenant && row.Key == unseen.Key && row.Ordinal > unseen.After && row.Ordinal <= unseen.Through)
            .OrderBy(row => row.Ordinal).Take(InMemoryStore.ParkPageLimit).Select(row => new { row.Ordinal, row.KeepUntil, row.CleanupAt }).ToListAsync(token);
        if (page.Find(row => row.KeepUntil >= unseen.RetainFrom && row.CleanupAt == row.KeepUntil) is not { } next)
            return (null, page.LastOrDefault()?.Ordinal ?? unseen.Through);
        var publication = await publications.SingleAsync(row => row.Ordinal == next.Ordinal, token);
        return (new(DurableKeyJson.Read<string>(publication.EventId), publication.Occurrence, (publication.Payload, publication.PayloadEscaped),
            publication.KeepUntil!.Value), next.Ordinal);
    }

    public Task<bool> IsSkippedAsync(EventWait wait, string key, string eventId, CancellationToken token)
    {
        var digest = FoundationRootCreator.OperationDigest(eventId);
        return store.Engine.Set<ParkSkippedEventEntity>()
            .AnyAsync(row => row.Reference == wait.Reference && row.Key == key && row.Wait == wait.Wait && row.Event == digest, token);
    }

    public async Task AdvanceWaitAsync(WaitBehind wait, long seen, (string Occurrence, InboxRow Message)? delivery, CancellationToken token)
    {
        var row = await Find(wait).SingleAsync(token);
        (row.CatchAfter, row.CatchThrough) = (seen, row.CatchThrough > seen ? row.CatchThrough : null);
        await DeliverAsync(delivery is var (occurrence, message) ? await EventPages.ClaimAsync(store.Engine, occurrence, [message], token) : [], token);
    }

    public Task ForgetUnseenEventsAsync(WaitBehind wait, CancellationToken token) => Find(wait).ExecuteUpdateAsync(set => set
        .SetProperty(row => row.Tenant, (string?)null).SetProperty(row => row.Registration, (string?)null).SetProperty(row => row.RetainFrom, (long?)null)
        .SetProperty(row => row.CatchAfter, (long?)null).SetProperty(row => row.CatchThrough, (long?)null), token);

    public async Task<IReadOnlyList<ExpiredEvent>> ReadExpiredEventsAsync(long now, IReadOnlyCollection<long>? among, int limit, CancellationToken token)
    {
        const int pending = (int)PublicationStatus.Pending, deadLettered = (int)PublicationStatus.DeadLettered;
        var (waits, dispatches) = (store.Engine.Set<StoredWait>(), store.Engine.Set<EventDispatchEntity>());
        var expired = store.Engine.Set<EventPublicationEntity>().Where(row => row.CleanupAt < now &&
            !waits.Any(wait => wait.Tenant == row.Tenant && wait.Key == row.Key && row.KeepUntil >= wait.RetainFrom && row.CleanupAt == row.KeepUntil &&
                row.Ordinal > wait.CatchAfter && row.Ordinal <= wait.CatchThrough) &&
            // Not Any: MySQL would then compare all expired events before it takes the first page.
            dispatches.Where(dispatch => dispatch.Occurrence == row.Occurrence &&
                (dispatch.Status == pending || dispatch.Status == deadLettered && row.ReceiptUntil >= now)).Max(dispatch => (int?)dispatch.Status) == null);
        if (among is not null) expired = expired.Where(row => among.Contains(row.Ordinal));
        return await expired.OrderBy(row => row.CleanupAt).ThenBy(row => row.Ordinal).Take(limit).Select(row => new ExpiredEvent(row.Ordinal, row.Tenant, row.Key,
            row.Occurrence, row.ReceiptUntil, row.CleanupAt == row.KeepUntil ? row.KeepUntil : null)).ToListAsync(token);
    }

    public async Task RaiseEventHorizonAsync(string tenant, long through, CancellationToken token)
    {
        var horizon = store.Engine.Set<EventHorizonEntity>().Where(row => row.Tenant == tenant && row.Through < through);
        if (await RaiseAsync() == 1) return;
        await store.Engine.Database.ExecuteSqlRawAsync(store.Dialect.AddEventHorizon, [tenant], token);
        await RaiseAsync();

        Task<int> RaiseAsync() => horizon.ExecuteUpdateAsync(set => set.SetProperty(row => row.Through, through), token);
    }

    public async Task<bool> ForgetDeliveriesAsync(IReadOnlyCollection<string> occurrences, int limit, CancellationToken token)
    {
        var receipts = store.Engine.Set<EventLiveReceiptEntity>().Where(row => occurrences.Contains(row.Occurrence));
        var page = await receipts.OrderBy(row => row.Occurrence).ThenBy(row => row.Delivery).Take(limit)
            .Select(row => new { row.Occurrence, row.Delivery }).ToListAsync(token);
        if (page.Count < limit)
        {
            if (page.Count > 0) await receipts.ExecuteDeleteAsync(token);
            return true;
        }
        // Two deletes, because the database can find the rows of each directly by key.
        var last = page[^1];
        var complete = page.Select(row => row.Occurrence).Where(occurrence => occurrence != last.Occurrence).Distinct().ToArray();
        if (complete.Length > 0) await receipts.Where(row => complete.Contains(row.Occurrence)).ExecuteDeleteAsync(token);
        await receipts.Where(row => row.Occurrence == last.Occurrence && string.Compare(row.Delivery, last.Delivery) <= 0).ExecuteDeleteAsync(token);
        return false;
    }

    public Task ReduceToReceiptsAsync(IReadOnlyCollection<ExpiredEvent> events, CancellationToken token) => Find(events).ExecuteUpdateAsync(set => set
        .SetProperty(row => row.Payload, (string?)null).SetProperty(row => row.PayloadEscaped, false)
        .SetProperty(row => row.KeepUntil, (long?)null).SetProperty(row => row.CleanupAt, row => row.ReceiptUntil!.Value), token);

    public async Task DeleteEventsAsync(IReadOnlyCollection<ExpiredEvent> events, CancellationToken token)
    {
        var occurrences = events.Select(row => row.Occurrence).ToArray();
        await store.Engine.Set<EventDispatchEntity>().Where(row => occurrences.Contains(row.Occurrence)).ExecuteDeleteAsync(token);
        await Find(events).ExecuteDeleteAsync(token);
    }

    private IQueryable<StoredWait> Find(WaitBehind wait) => store.Engine.Set<StoredWait>()
        .Where(row => row.Key == wait.Key && row.Actor == wait.Actor && row.Wait == wait.Wait && row.Registration == wait.Registration);

    private IQueryable<EventPublicationEntity> Find(IReadOnlyCollection<ExpiredEvent> events)
    {
        var ordinals = events.Select(row => row.Ordinal).ToArray();
        return store.Engine.Set<EventPublicationEntity>().Where(row => ordinals.Contains(row.Ordinal));
    }
}
