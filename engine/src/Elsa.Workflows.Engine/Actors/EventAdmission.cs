using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>The rules that admit an event from outside the workflows, and that choose who gets it.</summary>
internal sealed partial class EventAdmission(IDeliveryStore store, TimeSpan deduplicationWindow, RootAdmissionPressure? pressure)
{
    private sealed class CallerIsLate : Exception;

    /// <summary>
    /// Admits an event. The owner of its partition delivers it afterwards, in pages, to the workflows that wait for it and to those that it starts. A
    /// workflow that begins to wait while the event is kept gets it too.
    /// </summary>
    internal async Task<Admission> PublishAsync(string tenant, string key, string id, string? payload, AddOptions? options, CancellationToken token)
    {
        if (Refuse(key, id, payload, options) is { } refusal) return refusal;
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Input);
        var (qualified, retention) = (Qualify(tenant, key), options?.KeepFor ?? TimeSpan.Zero);
        var admission = await RunAsync([qualified], attempt, async (transaction, now, ct) =>
        {
            var receipt = await FindReceiptAsync(transaction, tenant, qualified, id, ct);
            if (receipt is not null && IsLive(receipt, now))
                return new(AdmissionOutcome.Duplicate) { Publication = new(key, id, receipt.Incarnation, receipt.Status) };
            attempt?.RequireCapacity();

            var published = Create(tenant, qualified, id, payload, now, keepUntil: checked(now + (long)retention.TotalMilliseconds));
            var publisher = PublisherOf(published, (await transaction.ReadIssuerAsync(ct)).PartitionCount);
            attempt?.Require(publisher.Partition);
            var starts = await transaction.MeasureEventStartsAsync(tenant, qualified, FoundationMetadataLimits.MaxTurnSends, ct);
            if (starts.Count > FoundationMetadataLimits.MaxTurnSends || starts.Bytes > FoundationMetadataLimits.MessageContentBytes) throw EventMessages.TooMany();
            if (receipt is not null) await transaction.EndEventReceiptAsync(tenant, qualified, id, ct);
            await transaction.KeepEventAsync(published, publisher, starts.Count > 0, ct);
            return new Admission(AdmissionOutcome.Accepted) { Publication = new(key, id, published.Incarnation, PublicationStatus.Pending) };
        }, token);
        if (admission.Outcome == AdmissionOutcome.Accepted) attempt?.Committed();
        return admission;
    }

    /// <summary>
    /// Admits an event whose publisher <paramref name="request"/> waits for the answers. It goes at once to the workflows that wait for it, and is not
    /// kept.
    /// </summary>
    /// <param name="request">The caller. This says how many answers it can expect.</param>
    /// <param name="key">The event's key, without its tenant.</param>
    /// <param name="payload">The event's content.</param>
    /// <param name="token">Stops the work.</param>
    /// <param name="reserved">An attempt that the caller of this method already began.</param>
    internal async Task<HeldRootAdmission> PublishAsync(HeldRootRequest request, string key, string? payload, CancellationToken token,
        RootAdmissionPressure.Attempt? reserved = null)
    {
        if (!request.IsOpen || Refuse(key, request.Operation, payload, options: null) is not null) return HeldRootAdmission.Refused;
        using var begun = reserved is null ? pressure?.Begin(request.Tenant, RootAdmissionKind.Input) : null;
        var attempt = reserved ?? begun;
        try
        {
            var qualified = Qualify(request.Tenant, key);
            var admission = await RunAsync([qualified], attempt,
                (transaction, now, ct) => DeliverAsync(transaction, request, qualified, payload, now, attempt, ct), token);
            if (admission == HeldRootAdmission.Accepted) attempt?.Committed();
            return admission;
        }
        catch (CallerIsLate) { return HeldRootAdmission.Expired; }
    }

    private async Task<HeldRootAdmission> DeliverAsync(IEventTransaction transaction, HeldRootRequest request, string key, string? payload, long now,
        RootAdmissionPressure.Attempt? attempt, CancellationToken token)
    {
        if (!request.IsOpen) return HeldRootAdmission.Refused;
        if (request.Deadline <= now) return HeldRootAdmission.Expired;
        var (tenant, id) = (request.Tenant, request.Operation);
        var receipt = await FindReceiptAsync(transaction, tenant, key, id, token);
        if (receipt is not null && IsLive(receipt, now)) return HeldRootAdmission.Duplicate;

        var waits = await transaction.HoldEventWaitsAsync(tenant, key, id, FoundationMetadataLimits.MaxTurnSends + 1, token);
        if (waits.Count == 0) return HeldRootAdmission.NoWaiter;
        if (request.SingleWait && waits.Count != 1) return HeldRootAdmission.Refused;
        if (waits.Count > FoundationMetadataLimits.MaxTurnSends) throw EventMessages.TooMany();
        var published = Create(tenant, key, id, payload, now, keepUntil: null);
        var recipients = waits.Select(wait => wait.Actor).Distinct(StringComparer.Ordinal)
            .Select((actor, recipient) => (actor, recipient)).ToDictionary(item => item.actor, item => item.recipient, StringComparer.Ordinal);
        var body = RootAdmissionWire.EncodePayload(payload);
        var messages = waits.Select(wait =>
            EventMessages.Create(wait, key, id, published.Occurrence, body, published.ReceiptUntil, request.EventAddress(recipients[wait.Actor]))).ToArray();
        EventMessages.RequireFits(messages);
        attempt?.Require(PartitionsOf(messages));

        if (receipt is not null) await transaction.EndEventReceiptAsync(tenant, key, id, token);
        await transaction.DeliverEventAsync(published, messages, token);
        if (!request.IsOpen || request.Deadline <= await transaction.ReadClockAsync(token)) throw new CallerIsLate();
        // Before the commit, because an answer can arrive right after it.
        request.ExpectEventRecipients(recipients.Count);
        if (request.SingleWait) request.Receiver = new ActorRef(waits[0].Reference);
        return HeldRootAdmission.Accepted;
    }

    /// <summary>Runs <paramref name="work"/>, which gets the store's time, while nobody else publishes for these keys or begins to wait for them.</summary>
    private Task<T> RunAsync<T>(string[] keys, RootAdmissionPressure.Attempt? attempt, Func<IEventTransaction, long, CancellationToken, Task<T>> work,
        CancellationToken token)
    {
        // A busy attempt can only find an earlier event, so it does not wait for the right to write.
        return store.RunAsync(async (transaction, ct) =>
        {
            attempt?.RolledBack(); // The store may run this again.
            await transaction.LockEventKeysAsync(keys, ct);
            return await work(transaction, await transaction.ReadClockAsync(ct), ct);
        }, token, readOnly: attempt?.IsBusy == true);
    }

    private static Admission? Refuse(string key, string id, string? payload, AddOptions? options)
    {
        // Workflows publish under ids that begin with "~".
        if (id.StartsWith('~') || id.Length == 0 || !FoundationMetadataLimits.FitsName(id))
            return new(AdmissionOutcome.Refused, Reason: RefusalReason.InvalidEventId);
        return key.Length == 0 || !FoundationMetadataLimits.FitsLiveWaitName(key) || !FoundationMetadataLimits.FitsRetainedEventPayload(payload) ||
            options?.DueAt is not null || options?.KeepFor < TimeSpan.Zero ? new(AdmissionOutcome.Refused) : null;
    }

    private static async Task<EventReceipt?> FindReceiptAsync(IEventTransaction transaction, string tenant, string key, string id, CancellationToken token)
    {
        var receipt = await transaction.FindEventReceiptAsync(tenant, key, id, token);
        return receipt is null || receipt.EventId == id ? receipt
            : throw new StoreFormatException("The public event receipt operation differs from its admitted identity.");
    }

    /// <summary>Whether a new event cannot use the id yet. An event that is still being delivered keeps it.</summary>
    private static bool IsLive(EventReceipt receipt, long now) => receipt.Until >= now || receipt.Status == PublicationStatus.Pending;

    private NewEvent Create(string tenant, string key, string id, string? payload, long now, long? keepUntil)
    {
        var incarnation = Guid.NewGuid();
        return new(tenant, key, id, incarnation, FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new[] { "outside", key, incarnation.ToString("N") })),
            payload, now, checked(now + (long)deduplicationWindow.TotalMilliseconds), keepUntil);
    }

    private static InstanceRef PublisherOf(NewEvent published, int partitions) =>
        InstanceRef.In(InstanceRef.Spread(TicketOf(published), partitions), "publisher");

    /// <summary>The id of the ticket with which the event is delivered.</summary>
    internal static string TicketOf(NewEvent published) =>
        FoundationEventIdentity.PublishId(new(published.Key, published.Id, Payload: null, KeepUntil: 0), published.Incarnation);

    private static int[] PartitionsOf(IEnumerable<InboxRow> messages) => messages.Select(message => message.Partition).Distinct().ToArray();

    /// <summary>The key under which the store knows an event key of the tenant.</summary>
    internal static string Qualify(string tenant, string key) => tenant + "_" + key;
}
