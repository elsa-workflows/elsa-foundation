using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal static partial class RootEventAdmission
{
    internal static PreparedWaitDelivery[] SnapshotPreparedWaitDeliveries(string operation, string sourceDigest,
        IReadOnlyList<PreparedWaitDelivery> deliveries)
    {
        ArgumentNullException.ThrowIfNull(deliveries);
        if (!IsDigest(operation) || !IsDigest(sourceDigest))
            throw new ArgumentException("A prepared wait handoff requires its bounded source identity and route keys.");
        if (!PreparedWaitDelivery.FitsEnvelope(deliveries))
            throw new ArgumentException("The prepared wait handoff does not fit its committed delivery envelope.");
        return deliveries.OrderBy(delivery => delivery.Key, StringComparer.Ordinal).ToArray();

        static bool IsDigest(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    }

    internal static async Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(EngineDb db, string tenant, string operation,
        string sourceDigest, PreparedWaitDelivery[] deliveries, bool allowNew, long now, TimeSpan window, RootAdmissionPressure.Attempt? pressure, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null)
            throw new NotSupportedException("Prepared waits require the selected Foundation admission transaction.");
        var request = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new { sourceDigest, deliveries }));
        await using var engine = EngineDialect.For(db).Open(db);
        if (await engine.Set<PreparedWaitReceiptEntity>().SingleOrDefaultAsync(row => row.Tenant == tenant && row.Operation == operation, token) is { } saved)
        {
            if (saved.Request != request) throw new InvalidOperationException("The source identity already names a different wait handoff.");
            return new(saved.Cohort, saved.Count);
        }

        if (!allowNew) throw new NotSupportedException("The current HTTP route does not allow a new wait handoff.");
        var occurrence = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new[] { "prepared-waits", tenant, operation }));
        var eventId = "prepared-waits:" + operation;
        var until = checked(now + (long)window.TotalMilliseconds);
        var messages = new List<StoredMessage>();
        foreach (var delivery in deliveries)
        {
            var key = tenant + "_" + delivery.Key;
            var waits = await HoldWaitsAsync(db, engine, tenant, key, eventId, after: null, FoundationMetadataLimits.MaxTurnSends + 1, token);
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
            if (waits.Count > FoundationMetadataLimits.MaxTurnSends - messages.Count) throw FanoutFull();
            var body = EncodePayload(content);
            messages.AddRange(waits.Select(wait => Deliver(wait, key, eventId, occurrence, body, until)));
        }
        // A wait can be selected only once, even if more than one permitted key names that registration.
        messages = messages.DistinctBy(message => message.Id, StringComparer.Ordinal).ToList();
        RequireFits(messages);
        if (messages.Count != 0) pressure?.Require(messages.Select(message => message.Partition).Distinct().ToArray());
        var cohort = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(messages.Select(message => message.Id).ToArray()));
        engine.Add(new PreparedWaitReceiptEntity { Tenant = tenant, Operation = operation, Request = request, Cohort = cohort, Count = messages.Count });
        await DeliveryStore.SendAsync(db, engine, messages, token);
        return new(cohort, messages.Count);
    }
}
