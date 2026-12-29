using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryTransaction
{
    [CrossesPartitions(CrossPartitionWork.EventStartRegistration)]
    public Task LockEventSlotAsync(string tenant, string slot, CancellationToken token) =>
        store.Dialect.LockKeysAsync(store.Db, [$"event-start-slot:{tenant}_{slot}"], token);

    public Task<EventSlot?> FindEventSlotAsync(string tenant, string slot, CancellationToken token) =>
        store.Engine.Set<EventStartSlotEntity>().Where(row => row.Tenant == tenant && row.Slot == slot)
            .Select(row => new EventSlot(row.Revision, row.Fingerprint)).SingleOrDefaultAsync(token);

    public async Task<IReadOnlyList<string>> ReadEventSlotKeysAsync(string tenant, string slot, CancellationToken token) =>
        await SlotKeys(tenant, slot).Select(row => row.Key).Distinct().ToListAsync(token);

    public async Task ReplaceEventSlotAsync(string tenant, string slot, EventSlot next, IReadOnlyList<EventSlotKey> keys, CancellationToken token)
    {
        var stored = await store.Engine.Set<EventStartSlotEntity>().SingleOrDefaultAsync(row => row.Tenant == tenant && row.Slot == slot, token) ??
            store.Engine.Add(new EventStartSlotEntity { Tenant = tenant, Slot = slot }).Entity;
        (stored.Revision, stored.Fingerprint) = (next.Revision, next.Fingerprint);
        await SlotKeys(tenant, slot).ExecuteDeleteAsync(token);
        store.Engine.AddRange(keys.Select(key => new EventStartRegistrationEntity
            { Tenant = tenant, Slot = slot, Ordinal = key.Ordinal, Node = key.Node, Key = key.Key, Authority = key.Authority }));
        await store.Engine.SaveChangesAsync(token);
    }

    public async Task<StoredEventStart?> FindEventStartAsync(string tenant, string id, bool exclusive, CancellationToken token)
    {
        var starts = exclusive ? store.Dialect.Hold<EventStartTargetEntity>(store.Engine, "\"Tenant\" = {0} AND \"Id\" = {1}", tenant, id)
            : store.Engine.Set<EventStartTargetEntity>().Where(row => row.Tenant == tenant && row.Id == id);
        if (await starts.AsNoTracking().SingleOrDefaultAsync(token) is not { } row) return null;
        // A birth outlives the ordinary start receipt and remains until the final sweep.
        return ToEventStart(row, isBorn: row.Reference is not null && await ActorBirths.Query(store.Engine).AnyAsync(birth => birth.Tenant == tenant &&
            birth.Reference == row.Reference && birth.Fingerprint == row.BirthFingerprint && birth.Creation == 1, token));
    }

    public async Task<long> ReadLastPendingEventStartAsync(string tenant, CancellationToken token) =>
        await PendingEventStarts(tenant).MaxAsync(row => (long?)row.Ordinal, token) ?? 0;

    public async Task<IReadOnlyList<StoredEventStart>> ReadPendingEventStartsAsync(string tenant, long after, long through, int limit,
        CancellationToken token)
    {
        var ordered = PendingEventStarts(tenant).Where(row => row.Ordinal > after && row.Ordinal <= through).OrderBy(row => row.Ordinal)
            .Select(row => new SizedRow<EventStartTargetEntity>
            {
                Row = row, Bytes = (long)EngineDbContext.ByteCount(row.Authority!) + EngineDbContext.ByteCount(row.Payload ?? "")
            });
        var page = await BoundedPage.ReadAsync(ordered, limit, FoundationMetadataLimits.MessageContentBytes, token);
        return page.Rows.ConvertAll(row => ToEventStart(row, isBorn: false));
    }

    public Task<bool> HasOpenEventStartsAsync(string tenant, string slot, long revision, CancellationToken token)
    {
        // One query, because a staged start becomes a pending one.
        var staged = store.Engine.Set<PagedEventStartEntity>().Where(row => row.Tenant == tenant && row.Slot == slot && row.Revision == revision);
        return PendingEventStarts(tenant).Where(row => row.Slot == slot && row.Revision == revision).Select(row => row.Slot)
            .Concat(staged.Select(row => row.Slot)).AnyAsync(token);
    }

    public async Task<bool> TrySettleEventStartAsync(string tenant, string id, string reference, string birthFingerprint, string intent, long until,
        CancellationToken token) =>
        await PendingEventStarts(tenant).Where(row => row.Id == id).ExecuteUpdateAsync(set => set.SetProperty(row => row.Reference, reference)
            .SetProperty(row => row.Intent, intent).SetProperty(row => row.BirthFingerprint, birthFingerprint)
            .SetProperty(row => row.Authority, (string?)null).SetProperty(row => row.Payload, (string?)null)
            .SetProperty(row => row.ReceiptUntil, row => row.ReceiptUntil > until ? row.ReceiptUntil : until), token) == 1;

    public Task DropEventStartAsync(string tenant, string id, CancellationToken token) =>
        PendingEventStarts(tenant).Where(row => row.Id == id).ExecuteDeleteAsync(token);

    public async Task<int> ForgetSettledEventStartsAsync(string tenant, long now, int limit, CancellationToken token)
    {
        var starts = store.Engine.Set<EventStartTargetEntity>();
        var expired = await starts.Where(row => row.Tenant == tenant && row.Reference != null && row.ReceiptUntil < now)
            .OrderBy(row => row.ReceiptUntil).ThenBy(row => row.Id).Take(limit).Select(row => row.Ordinal).ToArrayAsync(token);
        return expired.Length == 0 ? 0 : await starts.Where(row => expired.Contains(row.Ordinal)).ExecuteDeleteAsync(token);
    }

    private IQueryable<EventStartRegistrationEntity> SlotKeys(string tenant, string slot) =>
        store.Engine.Set<EventStartRegistrationEntity>().Where(row => row.Tenant == tenant && row.Slot == slot);

    private IQueryable<EventStartTargetEntity> PendingEventStarts(string tenant) =>
        store.Engine.Set<EventStartTargetEntity>().AsNoTracking().Where(row => row.Tenant == tenant && row.Reference == null);

    private static StoredEventStart ToEventStart(EventStartTargetEntity row, bool isBorn) => new(row.Ordinal, row.Id, row.Slot, row.Revision, row.EventId,
        row.Key, row.Authority, row.Payload, row.Reference is { } reference ? new(reference, row.Intent, isBorn) : null);
}
