using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal static partial class RootEventAdmission
{
    internal sealed class HeldPublicEventExpired : Exception;

    /// <summary>Accepts an event. The owner of its partition delivers it afterwards, in pages.</summary>
    internal static async Task<Contract.Admission> PublishOutsideAsync(EngineDb db, string tenant, string key, string id,
        string? payload, long now, TimeSpan retention, TimeSpan receiptWindow, RootAdmissionPressure.Attempt? attempt, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var (qualified, operation) = (tenant + "_" + key, FoundationRootCreator.OperationDigest(id));
        if (await RootPublicEventPublications.FindReplayAsync(engine, tenant, qualified, id, operation, now, token) is { } replay)
            return new(Contract.AdmissionOutcome.Duplicate) { Publication = replay };
        attempt?.RequireCapacity();

        var (incarnation, occurrence) = NewOccurrence(qualified);
        var keepUntil = checked(now + (long)retention.TotalMilliseconds);
        var receiptUntil = checked(now + (long)receiptWindow.TotalMilliseconds);
        var partitions = await engine.Set<ReferenceIssuerEntity>().Select(row => row.PartitionCount).SingleAsync(token);
        var ticket = RootPublicEventTicket.Outside(new(qualified, id, payload, keepUntil), incarnation, occurrence, partitions, receiptUntil);
        attempt?.Require(ticket.Target.Partition);
        try
        {
            await RootEventStarts.StageMatchesAsync(engine, tenant, ticket, FoundationMetadataLimits.MaxTurnSends,
                FoundationMetadataLimits.MessageContentBytes, token);
        }
        catch (RootEventStarts.FanoutExceeded) { throw FanoutFull(); }
        RootPublicEventPublications.Add(engine, tenant, qualified, id, operation, incarnation, occurrence, payload, now, receiptUntil, keepUntil);
        engine.Add(ticket.NewDispatch());
        await DeliveryStore.SendAsync(db, engine, [ticket.NewMessage()], token);
        return new(Contract.AdmissionOutcome.Accepted) { Publication = new(key, id, incarnation, Contract.PublicationStatus.Pending) };
    }

    /// <summary>Delivers an event at once to the workflows that wait for it, for a caller who waits for their answers. It is not kept.</summary>
    internal static async Task<HeldRootAdmission> PublishHeldPublicAsync(EngineDb db, HeldRootRequest request, string key,
        string? payload, long now, TimeSpan receiptWindow, RootAdmissionPressure.Attempt? attempt, CancellationToken token)
    {
        if (!request.IsOpen) return HeldRootAdmission.Refused;
        if (request.Caller.Deadline <= now) return HeldRootAdmission.Expired;
        await using var engine = EngineDialect.For(db).Open(db);
        var (tenant, id) = (request.Tenant, request.Caller.Id);
        var (qualified, operation) = (tenant + "_" + key, FoundationRootCreator.OperationDigest(id));
        if (await RootPublicEventPublications.FindReplayAsync(engine, tenant, qualified, id, operation, now, token) is not null)
            return HeldRootAdmission.Duplicate;

        var waits = await HoldWaitsAsync(db, engine, tenant, qualified, id, after: null, FoundationMetadataLimits.MaxTurnSends + 1, token);
        if (waits.Count == 0) return HeldRootAdmission.NoWaiter;
        if (request.SingleWait && waits.Count != 1) return HeldRootAdmission.Refused;
        if (waits.Count > FoundationMetadataLimits.MaxTurnSends) throw FanoutFull();
        var (incarnation, occurrence) = NewOccurrence(qualified);
        var receiptUntil = checked(now + (long)receiptWindow.TotalMilliseconds);
        var recipients = waits.Select(wait => wait.Actor).Distinct(StringComparer.Ordinal)
            .Select((actor, recipient) => (actor, recipient)).ToDictionary(item => item.actor, item => item.recipient, StringComparer.Ordinal);
        var body = EncodePayload(payload);
        var messages = waits.ConvertAll(wait => Deliver(wait, qualified, id, occurrence, body, receiptUntil, request.EventAddress(recipients[wait.Actor])));
        RequireFits(messages);

        RootPublicEventPublications.Add(engine, tenant, qualified, id, operation, incarnation, occurrence, payload, now, receiptUntil, keepUntil: null);
        attempt?.Require(messages.Select(message => message.Partition).Distinct().ToArray());
        await DeliveryStore.SendAsync(db, engine, messages, token);
        var committedAt = await EngineDialect.For(db).ReadTimeAsync(db, token);
        if (!request.IsOpen || request.Caller.Deadline <= committedAt) throw new HeldPublicEventExpired();
        request.Caller.ExpectEventRecipients(recipients.Count);
        if (request.SingleWait) request.Receiver = new ActorCore.ActorRef(waits[0].Reference);
        return HeldRootAdmission.Accepted;
    }

    internal static bool IsValidPublicRequest(HeldRootRequest request, string key, string? payload) =>
        request.IsOpen && RootPublicEventPublications.Validate(key, request.Caller.Id, payload, null) is null;

    private static (Guid Incarnation, string Occurrence) NewOccurrence(string key)
    {
        var incarnation = Guid.NewGuid();
        return (incarnation, FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new[] { "outside", key, incarnation.ToString("N") })));
    }
}
