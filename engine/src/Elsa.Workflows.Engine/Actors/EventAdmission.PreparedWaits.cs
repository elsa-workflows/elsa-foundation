using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Actors.Core;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

internal sealed partial class EventAdmission
{
    /// <summary>
    /// Delivers to the waits that workflows prepared for an outside source, all of them or none. A repeat gets the receipt of the first delivery.
    /// </summary>
    /// <param name="scope">Whose workflows these are.</param>
    /// <param name="operation">The source's digest for this delivery.</param>
    /// <param name="sourceDigest">The digest of the source.</param>
    /// <param name="deliveries">What goes to which waits.</param>
    /// <param name="allowNew">Whether this may be the first delivery. Without it, only a repeat is answered.</param>
    /// <param name="token">Stops the work.</param>
    /// <param name="reserved">An attempt that the caller of this method already began.</param>
    internal async Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(BoundScope scope, string operation, string sourceDigest,
        IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null)
    {
        if (scope.IsHostIsolated) throw new ArgumentException("A prepared external wait source requires an ordinary tenant.", nameof(scope));
        ArgumentNullException.ThrowIfNull(deliveries);
        if (!IsDigest(operation) || !IsDigest(sourceDigest))
            throw new ArgumentException("A prepared wait handoff requires its bounded source identity and route keys.");
        if (!PreparedWaitDelivery.FitsEnvelope(deliveries))
            throw new ArgumentException("The prepared wait handoff does not fit its committed delivery envelope.");
        var (tenant, ordered) = (scope.Tenant, deliveries.OrderBy(delivery => delivery.Key, StringComparer.Ordinal).ToArray());
        var request = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new { sourceDigest, deliveries = ordered }));

        using var begun = reserved is null ? pressure?.Begin(tenant, RootAdmissionKind.Input) : null;
        var attempt = reserved ?? begun;
        var receipt = await RunAsync([tenant + "\u001fprepared-waits:" + operation, .. ordered.Select(delivery => Qualify(tenant, delivery.Key))], attempt,
            async (transaction, now, ct) =>
            {
                if (await transaction.FindDeliveredWaitsAsync(tenant, operation, ct) is { } delivered)
                    return delivered.Request == request ? delivered.Receipt
                        : throw new InvalidOperationException("The source identity already names a different wait handoff.");
                if (!allowNew) throw new NotSupportedException("The current HTTP route does not allow a new wait handoff.");
                attempt?.RequireCapacity();

                var messages = await SelectAsync(transaction, tenant, operation, ordered, now, ct);
                EventMessages.RequireFits(messages);
                if (messages.Length != 0) attempt?.Require(PartitionsOf(messages));
                var cohort = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(messages.Select(message => message.Id).ToArray()));
                var created = new PreparedWaitReceipt(cohort, messages.Length);
                await transaction.DeliverWaitsAsync(tenant, operation, new(request, created), messages, ct);
                return created;
            }, token);
        attempt?.Committed();
        return receipt;

        static bool IsDigest(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    }

    private async Task<InboxRow[]> SelectAsync(IEventTransaction transaction, string tenant, string operation, PreparedWaitDelivery[] deliveries, long now,
        CancellationToken token)
    {
        var occurrence = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new[] { "prepared-waits", tenant, operation }));
        var eventId = "prepared-waits:" + operation;
        var until = checked(now + (long)deduplicationWindow.TotalMilliseconds);
        var messages = new List<InboxRow>();
        foreach (var delivery in deliveries)
        {
            var key = Qualify(tenant, delivery.Key);
            var waits = await transaction.HoldEventWaitsAsync(tenant, key, eventId, FoundationMetadataLimits.MaxTurnSends + 1, token);
            if (waits.Count == 0) continue;
            var conflicts = delivery.RequiredWaitSuffix is { } suffix
                ? waits.Any(wait => !wait.Wait.EndsWith(suffix, StringComparison.Ordinal) &&
                    (delivery.AlternateWaitSuffix is not { } alternate || !wait.Wait.EndsWith(alternate, StringComparison.Ordinal)))
                : delivery.Payload is null;
            // The extra row is the bounded read's overflow marker. A probe must never vouch for
            // unseen matches, even when every row in its returned page has the expected stamp.
            var oversizedProbe = delivery.Payload is null && waits.Count > FoundationMetadataLimits.MaxTurnSends;
            if (conflicts || oversizedProbe) throw new PreparedWaitAuthorityConflictException();
            if (delivery.Payload is not { } content) continue;
            if (waits.Count > FoundationMetadataLimits.MaxTurnSends - messages.Count) throw EventMessages.TooMany();
            var body = RootAdmissionWire.EncodePayload(content);
            messages.AddRange(waits.Select(wait => EventMessages.Create(wait, key, eventId, occurrence, body, until)));
        }
        // A wait can be selected only once, even if more than one permitted key names that registration.
        return messages.DistinctBy(message => message.Id, StringComparer.Ordinal).ToArray();
    }
}
