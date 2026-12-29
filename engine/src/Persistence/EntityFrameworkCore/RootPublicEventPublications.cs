using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Published events. The database keeps an event for the workflows that start to wait for it within its retention, and a receipt that
/// refuses the same event id. Whoever changes the events of a key holds the lock of that key.
/// </summary>
internal static class RootPublicEventPublications
{
    /// <summary>Adds an event. Its payload is kept only when <paramref name="keepUntil"/> says until when.</summary>
    internal static EventPublicationEntity Add(EngineDbContext engine, string tenant, string key, string id, string operation, Guid incarnation,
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
    internal static async Task<long> RetentionThresholdAsync(EngineDb db, EngineDbContext engine, string tenant, long now, CancellationToken token)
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
}
