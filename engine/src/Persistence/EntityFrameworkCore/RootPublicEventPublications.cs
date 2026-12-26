using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Published events. The database keeps an event for the workflows that start to wait for it within its retention, and a receipt that
/// refuses the same event id. Whoever changes the events of a key holds the lock of that key.
/// </summary>
internal static partial class RootPublicEventPublications
{
    internal static Contract.Admission? Validate(string key, string id, string? payload, Contract.AddOptions? add)
    {
        if (id.StartsWith('~') || id.Length == 0 || !FoundationMetadataLimits.FitsName(id))
            return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.InvalidEventId);
        return key.Length == 0 || !FoundationMetadataLimits.FitsLiveWaitName(key) ||
            !FoundationMetadataLimits.FitsRetainedEventPayload(payload) ||
            add?.DueAt is not null || add?.KeepFor < TimeSpan.Zero
                ? new(Contract.AdmissionOutcome.Refused) : null;
    }

    /// <summary>
    /// The receipt of an earlier event with this id, or null when the id can be used. A receipt that expired goes, unless its event is still
    /// being delivered.
    /// </summary>
    internal static async Task<Contract.PublicationReceipt?> FindReplayAsync(ActorFoundationDbContext engine, string tenant, string key, string id,
        string operation, long now, CancellationToken token)
    {
        var dispatches = engine.Set<EventDispatchEntity>();
        var receipts = engine.Set<EventPublicationEntity>()
            .Where(row => row.Tenant == tenant && row.Key == key && row.Operation == operation && row.ReceiptUntil != null);
        var receipt = await receipts.Select(row => new
        {
            row.Incarnation, row.EventId, row.ReceiptUntil,
            Status = dispatches.Where(dispatch => dispatch.Occurrence == row.Occurrence).Select(dispatch => (int?)dispatch.Status).FirstOrDefault()
        }).SingleOrDefaultAsync(token);
        if (receipt is null) return null;
        if (DurableKeyJson.Read<string>(receipt.EventId) != id)
            throw new StoreFormatException("The public event receipt operation differs from its admitted identity.");
        var status = (Contract.PublicationStatus?)receipt.Status ?? Contract.PublicationStatus.Matched;
        if (receipt.ReceiptUntil < now && status != Contract.PublicationStatus.Pending)
        {
            await receipts.ExecuteUpdateAsync(set => set.SetProperty(row => row.ReceiptUntil, (long?)null), token);
            return null;
        }
        return new(key[(tenant.Length + 1)..], id, Guid.ParseExact(receipt.Incarnation, "N"), status);
    }

    /// <summary>Adds an event. Its payload is kept only when <paramref name="keepUntil"/> says until when.</summary>
    internal static EventPublicationEntity Add(ActorFoundationDbContext engine, string tenant, string key, string id, string operation, Guid incarnation,
        string occurrence, string? payload, long now, long? receiptUntil, long? keepUntil)
    {
        var (text, escaped) = RootAdmissionWire.EncodePayload(keepUntil is not null ? payload : null);
        return engine.Add(new EventPublicationEntity
        {
            Tenant = tenant, Key = key, Operation = operation, Incarnation = incarnation.ToString("N"), Occurrence = occurrence,
            EventId = DurableKeyJson.Write(id), Payload = text, PayloadEscaped = escaped, ReceiptUntil = receiptUntil, KeepUntil = keepUntil,
            CleanupAt = keepUntil ?? now
        }).Entity;
    }

    /// <summary>
    /// The earliest retention that an event needs for a new wait of <paramref name="tenant"/> to get it. The clock of the database can move back
    /// after a cleanup, so this never lies before what was deleted.
    /// </summary>
    internal static async Task<long> RetentionThresholdAsync(KernelDb db, ActorFoundationDbContext engine, string tenant, long now, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        // Held, so that a cleanup that raises it waits until the new wait can be seen.
        var horizon = dialect.HoldShared<EventHorizonEntity>(engine, "\"Tenant\" = {0}", tenant).Select(row => (long?)row.Through);
        var through = await horizon.SingleOrDefaultAsync(token);
        if (through is null)
        {
            await engine.Database.ExecuteSqlRawAsync(dialect.AddEventHorizon, [tenant], token);
            through = await horizon.SingleAsync(token);
        }
        return Math.Max(now, checked(through!.Value + 1));
    }

    private static async Task RaiseHorizonAsync(KernelDb db, ActorFoundationDbContext engine, string tenant, long through, CancellationToken token)
    {
        var horizon = engine.Set<EventHorizonEntity>().Where(row => row.Tenant == tenant && row.Through < through);
        if (await RaiseAsync() == 1) return;
        await engine.Database.ExecuteSqlRawAsync(EngineDialect.For(db).AddEventHorizon, [tenant], token);
        await RaiseAsync();

        Task<int> RaiseAsync() => horizon.ExecuteUpdateAsync(set => set.SetProperty(row => row.Through, through), token);
    }
}
