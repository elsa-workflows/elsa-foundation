using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal static partial class RootEventAdmission
{
    /// <summary>Delivers a kept event to the next workflows that wait for it, and records in <paramref name="dispatch"/> how far that came.</summary>
    internal static async Task DeliverPageAsync(KernelDb db, ActorFoundationDbContext engine, EventPublicationEntity publication, EventDispatchEntity dispatch,
        CancellationToken token)
    {
        SubscriptionPosition? after = dispatch.LiveThroughActor is { } actor ? new(actor, dispatch.LiveThroughWait!) : null;
        var eventId = DurableKeyJson.Read<string>(publication.EventId);
        var waits = await HoldWaitsAsync(db, engine, publication.Tenant, publication.Key, eventId, after, InMemoryStore.ParkPageLimit, token);
        var (messages, bytes) = (new List<StoredMessage>(waits.Count), 0L);
        foreach (var wait in waits)
        {
            var message = Deliver(wait, publication.Key, eventId, publication.Occurrence, (publication.Payload, publication.PayloadEscaped), publication.KeepUntil!.Value);
            var size = ContentBytes(message);
            if (size > EfStore.RootContentBytes) throw new StoreFormatException("A publication has a wait outside the committed Event envelope.");
            if (messages.Count > 0 && bytes + size > ParkRecoveryCredit.LimitBytes) break;
            messages.Add(message);
            bytes += size;
            (dispatch.LiveThroughActor, dispatch.LiveThroughWait) = (wait.Actor, wait.Wait);
        }
        dispatch.LiveComplete = messages.Count == waits.Count && waits.Count < InMemoryStore.ParkPageLimit;
        if (dispatch.LiveComplete && !await RootEventStarts.HasStagedMatchesAsync(engine, publication.Occurrence, token))
            dispatch.Status = (int)Contract.PublicationStatus.Matched;

        // A workflow that began to wait after the event was published can have got it already, by looking at the kept events.
        await SendAsync(db, engine, await ClaimAsync(engine, publication.Occurrence, messages, token), token);
    }

    /// <summary>Records these deliveries of an event, and returns those that had not been made before.</summary>
    internal static async Task<List<StoredMessage>> ClaimAsync(ActorFoundationDbContext engine, string occurrence, List<StoredMessage> messages,
        CancellationToken token)
    {
        if (messages.Count == 0) return messages;
        var deliveries = messages.Select(message => message.Id).ToArray();
        var delivered = await engine.Set<EventLiveReceiptEntity>().Where(row => row.Occurrence == occurrence && deliveries.Contains(row.Delivery))
            .Select(row => row.Delivery).ToHashSetAsync(token);
        var missing = messages.FindAll(message => !delivered.Contains(message.Id));
        engine.AddRange(missing.Select(message => new EventLiveReceiptEntity { Occurrence = occurrence, Delivery = message.Id }));
        return missing;
    }
}
