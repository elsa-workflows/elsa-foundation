using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Actors.Core;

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

    /// <summary>The record of how far this event has been delivered.</summary>
    internal static EventDispatchEntity NewDispatch(this RootPublicEventTicket ticket) =>
        new() { Occurrence = ticket.Occurrence, Ticket = ticket.Id, Target = ticket.Target.Id, Partition = ticket.Target.Partition };

    internal static IQueryable<EventDispatchEntity> PendingDispatch(this RootPublicEventTicket ticket, EngineDbContext engine) =>
        engine.Set<EventDispatchEntity>().Where(row => row.Occurrence == ticket.Occurrence && row.Ticket == ticket.Id &&
            row.Target == ticket.Target.Id && row.Partition == ticket.Target.Partition && row.Status == (int)Contract.PublicationStatus.Pending);

    /// <summary>Gives up on the publication. The caller rolls back the whole transaction if the dispatch or ticket changed.</summary>
    internal static async Task<bool> DeadLetterAsync(this RootPublicEventTicket ticket, EngineDb db, EngineDbContext engine,
        bool fromPark, CancellationToken token)
    {
        ticket.RequireActive();
        // An initial ticket still carries the event. There is no dispatch until its first page commits.
        if (!ticket.Initial && await ticket.PendingDispatch(engine)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, (int)Contract.PublicationStatus.DeadLettered), token) != 1)
            return false;
        if (!await ticket.AbandonAsync(db, engine, fromPark, token)) return false;
        await RootEventStarts.DiscardStagedMatchesAsync(engine, ticket.Occurrence, token);
        return true;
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
