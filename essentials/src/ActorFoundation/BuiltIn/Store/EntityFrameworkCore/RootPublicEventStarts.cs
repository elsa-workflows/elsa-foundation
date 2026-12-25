using System.Text;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.EventStartStatements;
using static Kernel.Foundation.Hosting.RootAdmissionWire;

namespace Kernel.EntityFramework;

/// <summary>Public start subscriptions and the immutable creator intents selected by a committed publication.</summary>
internal static partial class RootPublicEventStarts
{
    internal sealed class FanoutExceeded(string message) : StoreException(Failure.Definite, message);

    internal static void Validate(string actorType, string key, string wait, Contract.StartSpec? spec)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentException.ThrowIfNullOrEmpty(wait);
        if (!FoundationMetadataLimits.FitsLiveWaitName(key))
            throw new MetadataLimitExceeded(nameof(key), FoundationMetadataLimits.NameBytes);
        if (!FoundationMetadataLimits.FitsLiveWaitName(wait))
            throw new MetadataLimitExceeded(nameof(wait), FoundationMetadataLimits.NameBytes);
        if (spec is null) return;
        if (spec.Type != actorType || spec.Ephemeral || !Enum.IsDefined(spec.History))
            throw new NotSupportedException("Public event subscriptions require a durable start of the configured actor type.");
        HeaderLimits.ValidateStart(spec.Type, spec.TypeData, spec.Input);
        FoundationMetadataLimits.RequireContent(spec.Input, nameof(spec), FoundationMetadataLimits.EventStartInputBytes);
    }

    internal static async Task SetAsync(KernelDb db, string tenant, string key, string wait, Contract.StartSpec? spec, long now, CancellationToken token)
    {
        RequireTransaction(db);
        var host = await RootPublicEventHost.ReadAsync(db, token);
        if (host is { ProtectsStarts: true } || host is not null && spec is not null && host.ActorType != spec.Type)
            throw new NotSupportedException("The installed host does not authorize this public Event start.");
        var retainedFrom = spec is null ? now : await RootPublicEventPublications.RetentionThresholdAsync(db, tenant, now, token);
        var statements = EventStartStatements.For(db);
        if (spec is null) await statements.DeleteStartAsync(db, tenant, key, wait, token);
        else await statements.UpsertStartAsync(db, tenant, key, wait, DurableKeyJson.Write(spec), retainedFrom, token);
    }

    // The caller holds the key lock or the SQLite writer through the quote and copy. A replacement changes
    // only the registration; a publication that already selected its creator keeps the original template.
    internal static async Task<(int Count, long Bytes)> CaptureAsync(KernelDb db, string tenant, string key, string eventId,
        string publication, string? payload, int available, long availableBytes,
        CancellationToken token, int replyAddressBytes = 0)
    {
        RequireTransaction(db);
        if (await RootPublicEventHost.ReadAsync(db, token) is { ProtectsStarts: true }) return default;
        var statements = EventStartStatements.For(db);
        var quote = await statements.QuoteCaptureAsync(db, tenant, key, available, token);
        if (quote.Count == 0) return default;
        var (text, escaped) = EncodePayload(payload);
        var bytes = quote.Bytes + quote.Count * ((text is null ? 0 : Encoding.UTF8.GetByteCount(text)) + 2 * replyAddressBytes);
        if (quote.Count > available || bytes > availableBytes)
            throw new FanoutExceeded("The event's start subscriptions exceed the atomic delivery limit.");

        var captured = await statements.CaptureTargetsAsync(db, tenant, key, eventId, publication, text, escaped, token);
        RequireWritten(captured == quote.Count);
        return (captured, bytes);
    }

    internal static async Task<int[]> DispatchAsync(KernelDb db, string tenant, string publication, long until, CancellationToken token, Func<int, string>? replyTo = null,
        bool rememberDelivery = false, IReadOnlyList<string>? selectedRegistrations = null)
    {
        RequireTransaction(db);
        var host = await RootPublicEventHost.ReadAsync(db, token);
        if (host is { ProtectsStarts: true }) return [];
        var statements = EventStartStatements.For(db);
        var targets = await statements.ReadTargetsAsync(db, tenant, publication, selectedRegistrations, token);
        if (targets.Count == 0) return [];

        var issuer = await statements.ReadIssuerAsync(db, token)
            ?? throw new StoreFormatException("The public event root issuer is unavailable.");
        var prepared = new List<PreparedStart>(targets.Count);
        foreach (var target in targets)
        {
            var operation = "event/" + FoundationRootCreator.OperationDigest(publication + "/" + target.Registration);
            var name = tenant + "_" + operation;
            var actor = InstanceRef.In(InstanceRef.Spread(name, issuer.PartitionCount), name);
            var reference = FoundationRootCreator.ReferenceFor(issuer.Key, tenant, new(actor.Id, 1));
            var template = DurableKeyJson.Read<Contract.StartSpec>(target.Start);
            if (host is not null && host.ActorType != template.Type)
                throw new StoreFormatException("A captured Event start differs from the installed actor type.");
            var spec = new StartSpec(template.Type, template.TypeData, template.Input, History: (History)template.History);
            var replyAddress = replyTo?.Invoke(prepared.Count);
            var creator = FoundationRootCreator.Create(actor, operation, FoundationRootCreator.OperationDigest(operation), spec, null, replyAddress);
            var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
            var (creatorHeader, input) = EncodeCreator(creator);
            var payload = DecodePayload(target.Payload, target.PayloadEscaped);
            var id = DurableKeyJson.Read<string>(target.EventId);
            var (eventHeader, eventPayload, kind) = EncodeDirect(id, 1, Kinds.Event, payload, null, held: replyAddress is not null,
                new(target.Key, target.Wait), eventOccurrence: publication);
            if (!FitsEnvelope(creatorHeader, input, replyAddress) || !FitsEnvelope(eventHeader, eventPayload, replyAddress))
                throw new FanoutExceeded("The event's start or delivery exceeds the root envelope limit.");
            prepared.Add(new(target.Registration, actor, reference, fingerprint,
                new(creator.InboxKey.Id, 0, creator.Kind, creatorHeader, input, null, replyAddress),
                new(PublicEventOccurrence(reference, publication, id, target.Wait), InboxKey.FoundationOccurrenceScope,
                    kind, eventHeader, eventPayload, until, replyAddress)));
        }
        if (rememberDelivery)
            await RootPublicEventLiveWaits.RememberPublishedAsync(db, publication, prepared.Select(start => start.Event.Id).ToArray(), token);
        await statements.DispatchAsync(db, tenant, publication, prepared, token);
        var partitions = prepared.Select(start => start.Actor.Partition).Distinct().ToArray();
        db.InboxWrites.UnionWith(partitions);
        return partitions;
    }

    private static void RequireTransaction(KernelDb db)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Public event starts require a transaction.");
    }

    internal static void RequireWritten(bool written)
    {
        if (!written) throw new StoreFormatException("The public event start rows changed under the key lock.");
    }
}
