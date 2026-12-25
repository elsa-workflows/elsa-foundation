using System.Text;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.Foundation.Hosting.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal static partial class RootEventAdmission
{
    internal sealed class HeldPublicEventExpired : Exception;

    /// <summary>Accepts an event. The owner of its partition delivers it afterwards, in pages.</summary>
    internal static async Task<Contract.Admission> PublishOutsideAsync(KernelDb db, string tenant, string key, string id,
        string? payload, long now, TimeSpan retention, TimeSpan receiptWindow, RootAdmissionPressure.Attempt? attempt, CancellationToken token)
    {
        var (qualified, operation) = (tenant + "_" + key, FoundationRootCreator.OperationDigest(id));
        if (await RootPublicEventPublications.ReadReplayAsync(db, tenant, qualified, id, operation, now, token) is { } replay)
            return new(Contract.AdmissionOutcome.Duplicate) { Publication = replay };
        attempt?.RequireCapacity();

        var (incarnation, occurrence) = NewOccurrence(qualified);
        var keepThrough = checked(now + (long)retention.TotalMilliseconds);
        var receiptThrough = checked(now + (long)receiptWindow.TotalMilliseconds);
        var partitions = await PublicationStatements.For(db).ReadPartitionsAsync(db, token);
        if (partitions is not [> 0 and var count]) throw new StoreFormatException("The public Event publisher finds no installed partition count.");
        var ticket = RootPublicEventTicket.Outside(new(qualified, id, payload, keepThrough), incarnation, occurrence, count, receiptThrough);
        attempt?.Require(ticket.Target.Partition);
        await RootPublicEventPublications.InsertAsync(db, tenant, qualified, id, operation, incarnation, occurrence,
            payload, now, receiptThrough, keepThrough, token);
        try
        {
            await RootEventStarts.StageMatchesAsync(db, tenant, ticket, FoundationMetadataLimits.MaxTurnSends,
                FoundationMetadataLimits.MessageContentBytes, token);
        }
        catch (RootEventStarts.FanoutExceeded) { throw FanoutFull(); }
        await RootPublicEventDispatch.AddAsync(db, occurrence, ticket.Id, ticket.Target.Id, ticket.Target.Partition, token);
        await ticket.EnqueueAsync(db, token);
        return new(Contract.AdmissionOutcome.Accepted) { Publication = new(key, id, incarnation, Contract.PublicationStatus.Pending) };
    }

    /// <summary>Delivers an event at once to the workflows that wait for it, for a caller who waits for their answers. It is not kept.</summary>
    internal static async Task<HeldRootAdmission> PublishHeldPublicAsync(KernelDb db, HeldRootRequest request, string key,
        string? payload, long now, TimeSpan receiptWindow, RootAdmissionPressure.Attempt? attempt, CancellationToken token)
    {
        if (!request.IsOpen) return HeldRootAdmission.Refused;
        if (request.Caller.Deadline <= now) return HeldRootAdmission.Expired;
        var (tenant, id) = (request.Tenant, request.Caller.Id);
        var (qualified, operation) = (tenant + "_" + key, FoundationRootCreator.OperationDigest(id));
        if (await RootPublicEventPublications.ReadReplayAsync(db, tenant, qualified, id, operation, now, token) is not null)
            return HeldRootAdmission.Duplicate;

        var waits = await LiveEventStatements.For(db).ReadWaitsAsync(db, tenant, qualified, token, id);
        if (waits.Count == 0) return HeldRootAdmission.NoWaiter;
        if (request.SingleWait && waits.Count != 1) return HeldRootAdmission.Refused;
        if (waits.Count > FoundationMetadataLimits.MaxTurnSends) throw FanoutFull();
        var (incarnation, occurrence) = NewOccurrence(qualified);
        var recipients = waits.Select(wait => wait.Actor).Distinct(StringComparer.Ordinal)
            .Select((actor, recipient) => (actor, recipient)).ToDictionary(item => item.actor, item => item.recipient, StringComparer.Ordinal);
        var messages = new List<MessageEntity>(waits.Count);
        long bytes = 0;
        foreach (var wait in waits)
        {
            var address = request.EventAddress(recipients[wait.Actor]);
            var (header, body, kind) = EncodeDirect(id, 1, Kinds.Event, payload, null, held: true, new(qualified, wait.Wait),
                eventOccurrence: occurrence);
            bytes += Encoding.UTF8.GetByteCount(header) + (body is null ? 0 : Encoding.UTF8.GetByteCount(body)) + Encoding.UTF8.GetByteCount(address);
            if (!FitsEnvelope(header, body, address) || bytes > FoundationMetadataLimits.MessageContentBytes) throw FanoutFull();
            messages.Add(new MessageEntity
            {
                Id = PublicEventOccurrence(wait.Reference, occurrence, id, wait.Wait), InboxScope = InboxKey.FoundationOccurrenceScope,
                Target = wait.Actor, Partition = wait.Partition, Kind = kind, Start = header, Payload = body, ReplyTo = address
            });
        }

        var receiptThrough = checked(now + (long)receiptWindow.TotalMilliseconds);
        await RootPublicEventPublications.InsertAsync(db, tenant, qualified, id, operation, incarnation, occurrence,
            payload, now, receiptThrough, keepThrough: null, token);
        attempt?.Require(waits.Select(wait => wait.Partition).Distinct().ToArray());
        await LiveEventStatements.For(db).EnqueueAsync(db, messages, receiptThrough, token);
        var committedAt = await EventDispatchStatements.For(db).ReadClockAsync(db, token);
        if (!request.IsOpen || request.Caller.Deadline <= committedAt) throw new HeldPublicEventExpired();
        request.Caller.ExpectEventRecipients(recipients.Count);
        if (request.SingleWait) request.Receiver = new Contract.ActorRef(waits[0].Reference);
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
