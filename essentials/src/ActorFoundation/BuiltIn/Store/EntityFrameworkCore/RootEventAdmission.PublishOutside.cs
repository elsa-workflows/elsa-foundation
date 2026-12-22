using System.Text;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal static partial class RootEventAdmission
{
    internal sealed class HeldPublicEventExpired : Exception;

    internal static async Task<Contract.Admission> PublishOutsideAsync(KernelDb db, string tenant, string key, string id,
        string? payload, long now, TimeSpan retention, TimeSpan receiptWindow, RootAdmissionPressure.Attempt? attempt,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var (outcome, receipt) = await PublishPublicAsync(db, tenant, key, id, payload, now, retention, receiptWindow, attempt,
            bind, null, token);
        return new(outcome == HeldRootAdmission.Duplicate ? Contract.AdmissionOutcome.Duplicate : Contract.AdmissionOutcome.Accepted)
            { Publication = receipt };
    }

    internal static async Task<HeldRootAdmission> PublishHeldPublicAsync(KernelDb db, HeldRootRequest request, string key,
        string? payload, long now, TimeSpan receiptWindow, RootAdmissionPressure.Attempt? attempt,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        if (!request.IsOpen) return HeldRootAdmission.Refused;
        if (request.Caller.Deadline <= now) return HeldRootAdmission.Expired;
        var (outcome, _) = await PublishPublicAsync(db, request.Tenant, key, request.Caller.Id, payload, now, TimeSpan.Zero,
            receiptWindow, attempt, bind, request, token);
        return outcome;
    }

    internal static bool IsValidPublicRequest(HeldRootRequest request, string key, string? payload) =>
        request.IsOpen && RootPublicEventPublications.Validate(key, request.Caller.Id, payload, null) is null;

    private static async Task<(HeldRootAdmission Outcome, Contract.PublicationReceipt? Receipt)> PublishPublicAsync(KernelDb db,
        string tenant, string key, string id, string? payload, long now, TimeSpan retention, TimeSpan receiptWindow,
        RootAdmissionPressure.Attempt? attempt, Func<FormattableString, FormattableString>? bind, HeldRootRequest? caller,
        CancellationToken token)
    {
        var eventHost = await RootPublicEventHost.ReadAsync(db, bind, token);
        var qualified = tenant + "_" + key;
        var operation = FoundationRootCreator.OperationDigest(id);
        FormattableString BindPublic(FormattableString sql) => RootPublicEventStarts.Bind(sql, bind);
        if (await RootPublicEventPublications.ReadReplayAsync(db, tenant, qualified, id, operation, now, BindPublic, token) is { } replay)
            return (HeldRootAdmission.Duplicate, replay);
        if (caller is null) attempt?.RequireCapacity();

        var incarnation = Guid.NewGuid();
        var occurrence = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new[] { "outside", qualified, incarnation.ToString("N") }));
        // A one-way publication has a keep deadline even with a zero window. Only a held Event is live-only.
        long? keepThrough = caller is null ? checked(now + (long)retention.TotalMilliseconds) : null;
        var receiptThrough = checked(now + (long)receiptWindow.TotalMilliseconds);
        var keepInputsThrough = keepThrough ?? receiptThrough;
        if (caller is null && db.UsesRootPagedPublicEvents)
        {
            var partitions = await PublicationStatements.For(db).ReadPartitionsAsync(db, BindPublic, token);
            if (partitions is not [> 0 and var count]) throw new StoreFormatException("The public Event publisher has no installed partition source.");
            var publication = new EventRow(qualified, id, payload, keepInputsThrough);
            var dispatch = RootPublicEventTicket.Outside(publication, incarnation, occurrence, count, receiptThrough);
            attempt?.Require(dispatch.Target.Partition);
            await RootPublicEventPublications.InsertAsync(db, tenant, qualified, id, operation, incarnation, occurrence,
                payload, now, receiptThrough, keepThrough, BindPublic, token);
            if (db.UsesProtectedPublicEventStarts && eventHost is { ProtectsStarts: true })
            {
                try
                {
                    await RootEventStarts.StageMatchesAsync(db, tenant, dispatch, FoundationMetadataLimits.MaxTurnSends,
                        FoundationMetadataLimits.MessageContentBytes, bind, token);
                }
                catch (RootPublicEventStarts.FanoutExceeded) { throw FanoutFull(); }
            }
            await RootPublicEventDispatch.AddAsync(db, occurrence, dispatch.Id, dispatch.Target.Id, dispatch.Target.Partition, bind, token);
            await dispatch.EnqueueAsync(db, bind, token);
            return (HeldRootAdmission.Accepted, new(key, id, incarnation, Contract.PublicationStatus.Pending));
        }
        var waits = await ReadWaitsAsync(db, LiveEventStatements.For(db), tenant, qualified, BindLive, token, id);
        if (caller?.SingleWait == true && waits.Count != 1)
            return (waits.Count == 0 ? HeldRootAdmission.NoWaiter : HeldRootAdmission.Refused, null);
        if (waits.Count > FoundationMetadataLimits.MaxTurnSends) throw FanoutFull();
        var recipients = caller is null ? null : waits.Select(wait => wait.Actor!).Distinct(StringComparer.Ordinal)
            .Select((actor, recipient) => (actor, recipient)).ToDictionary(item => item.actor, item => item.recipient, StringComparer.Ordinal);
        var messages = new List<MessageEntity>(waits.Count);
        long bytes = 0;
        foreach (var wait in waits)
        {
            var address = caller?.EventAddress(recipients![wait.Actor!]);
            var (header, body, kind) = EncodeDirect(id, 1, Kinds.Event, payload, null, held: address is not null, new(qualified, wait.Wait!),
                eventOccurrence: occurrence);
            bytes += Encoding.UTF8.GetByteCount(header) + (body is null ? 0 : Encoding.UTF8.GetByteCount(body)) +
                (address is null ? 0 : Encoding.UTF8.GetByteCount(address));
            if (!FitsEnvelope(header, body, address) || bytes > FoundationMetadataLimits.MessageContentBytes) throw FanoutFull();
            messages.Add(new MessageEntity
            {
                Id = PublicEventOccurrence(wait.Reference!, occurrence, id, wait.Wait!), InboxScope = InboxKey.FoundationOccurrenceScope,
                Target = wait.Actor!, Partition = wait.Partition!.Value, Kind = kind, Start = header, Payload = body, ReplyTo = address
            });
        }

        int[] starts;
        int startCount;
        var liveRecipients = recipients?.Count ?? 0;
        try
        {
            var captured = caller is { SingleWait: true } or { WaitsOnly: true } ? default : await RootPublicEventStarts.CaptureAsync(db, tenant, qualified, id, occurrence, payload,
                FoundationMetadataLimits.MaxTurnSends - waits.Count, FoundationMetadataLimits.MessageContentBytes - bytes, bind, token,
                caller is null ? 0 : Encoding.UTF8.GetByteCount(caller.EventAddress(FoundationMetadataLimits.MaxTurnSends - 1)));
            startCount = captured.Count;
            if (caller is not null && liveRecipients == 0 && startCount == 0) return (HeldRootAdmission.NoWaiter, null);
            await RootPublicEventPublications.InsertAsync(db, tenant, qualified, id, operation, incarnation, occurrence,
                payload, now, receiptThrough, keepThrough, BindPublic, token);
            starts = startCount == 0 ? [] : await RootPublicEventStarts.DispatchAsync(db, tenant, occurrence, keepInputsThrough,
                bind, token, caller is null ? null : index => caller.EventAddress(liveRecipients + index),
                rememberDelivery: keepThrough is not null);
        }
        catch (RootPublicEventStarts.FanoutExceeded) { throw FanoutFull(); }
        if (waits.Count != 0 || starts.Length != 0)
            attempt?.Require(waits.Select(wait => wait.Partition!.Value).Concat(starts).Distinct().ToArray());
        if (messages.Count != 0)
        {
            if (keepThrough is not null)
                await RootPublicEventLiveWaits.RememberPublishedAsync(db, occurrence, messages.Select(message => message.Id).ToArray(), bind, token);
            await LiveEventStatements.For(db).EnqueueAsync(db, messages, keepInputsThrough, BindLive, "/*event-source*/", token);
        }
        if (caller is not null)
        {
            var committedAt = await EventDispatchStatements.For(db).ReadClockAsync(db, token);
            if (!caller.IsOpen || caller.Caller.Deadline <= committedAt) throw new HeldPublicEventExpired();
            caller.Caller.ExpectEventRecipients(liveRecipients + startCount);
            if (caller.SingleWait) caller.Receiver = new Contract.ActorRef(waits[0].Reference!);
        }
        return (HeldRootAdmission.Accepted, new(key, id, incarnation, Contract.PublicationStatus.Matched));

        FormattableString BindLive(FormattableString sql) => BindEventSource(sql, bind);
    }
}
