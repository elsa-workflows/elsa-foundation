using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.EventStartStatements;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

/// <summary>Public start subscriptions and the immutable creator intents selected by a committed publication.</summary>
internal static partial class RootPublicEventStarts
{
    internal const string Registrations = "FoundationPublicEventStarts";
    internal const string Targets = "FoundationPublicEventTargets";
    internal const string Source = "/*public-event-start-source*/";
    internal const string CatchUpIndex = "IX_FoundationPublicEventStarts_CatchUp";
    internal const string CatchUpColumns = """("Tenant","Key","Wait") WHERE "CatchAfter" < "CatchThrough" """;
    internal const string PendingTargetIndex = "IX_FoundationPublicEventTargets_Pending";
    internal const string PendingTargetColumns = """("Tenant", "Publication", "Wait") WHERE "Reference" IS NULL """;

    internal static string RegistrationColumns(bool sqlite)
    {
        var text = TextType(sqlite);
        var number = sqlite ? "INTEGER" : "bigint";
        return $"""
            "Tenant" {text} NOT NULL, "Key" {text} NOT NULL, "Wait" {text} NOT NULL,
            "Incarnation" {text} NOT NULL, "Start" {text} NOT NULL,
            "RetainFrom" {number} NOT NULL, "CatchAfter" {number} NOT NULL,
            "CatchThrough" {number} NOT NULL CHECK ("CatchAfter" <= "CatchThrough"),
            PRIMARY KEY ("Tenant", "Key", "Wait")
            """;
    }

    internal static string TargetColumns(bool sqlite)
    {
        var text = TextType(sqlite);
        var boolean = sqlite ? "INTEGER" : "boolean";
        return $"""
            "Tenant" {text} NOT NULL, "Publication" {text} NOT NULL, "Registration" {text} NOT NULL,
            "Key" {text} NOT NULL, "Wait" {text} NOT NULL, "EventId" {text} NOT NULL,
            "Start" {text} NOT NULL, "Payload" {text},
            "PayloadEscaped" {boolean} NOT NULL CHECK (NOT "PayloadEscaped" OR "Payload" IS NOT NULL),
            "Reference" {text} UNIQUE REFERENCES "FoundationRootBirths" ("Reference"),
            PRIMARY KEY ("Tenant", "Publication", "Registration")
            """;
    }

    private static string TextType(bool sqlite) => sqlite ? "TEXT COLLATE BINARY" : """text COLLATE "C" """;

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

    internal static async Task SetAsync(KernelDb db, string tenant, string key, string wait, Contract.StartSpec? spec, long now,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireTransaction(db, bind);
        var host = await RootPublicEventHost.ReadAsync(db, bind, token);
        if (host is { ProtectsStarts: true } || host is not null && spec is not null && host.ActorType != spec.Type)
            throw new NotSupportedException("The installed host does not authorize this public Event start.");
        var retainedFrom = spec is null ? now : await RootPublicEventPublications.RetentionThresholdAsync(db, tenant, now, bind, token);
        var statements = EventStartStatements.For(db);
        var rows = spec is null
            ? await statements.DeleteStartAsync(db, tenant, key, wait, bind, token)
            : await statements.UpsertStartAsync(db, tenant, key, wait, DurableKeyJson.Write(spec), retainedFrom, bind, token);
        if (rows == 0) RequireSource(await statements.IsSourceReadyAsync(db, bind, token));
    }

    // The caller holds the key lock or the SQLite writer through the quote and copy. A replacement changes
    // only the registration; a publication that already selected its creator keeps the original template.
    internal static async Task<(int Count, long Bytes)> CaptureAsync(KernelDb db, string tenant, string key, string eventId,
        string publication, string? payload, int available, long availableBytes, Func<FormattableString, FormattableString>? bind,
        CancellationToken token, int replyAddressBytes = 0)
    {
        RequireTransaction(db, bind);
        if (await RootPublicEventHost.ReadAsync(db, bind, token) is { ProtectsStarts: true }) return default;
        var statements = EventStartStatements.For(db);
        var quote = await statements.QuoteCaptureAsync(db, tenant, key, available, bind, token);
        RequireSource(quote.SourceReady);
        if (quote.Count == 0) return default;
        var (text, escaped) = EncodePayload(payload);
        var bytes = quote.Bytes + quote.Count * ((text is null ? 0 : Encoding.UTF8.GetByteCount(text)) + 2 * replyAddressBytes);
        if (quote.Count > available || bytes > availableBytes)
            throw new FanoutExceeded("The event's start subscriptions exceed the atomic delivery limit.");

        var captured = await statements.CaptureTargetsAsync(db, tenant, key, eventId, publication, text, escaped, bind, token);
        RequireSource(captured == quote.Count);
        return (captured, bytes);
    }

    internal static async Task<int[]> DispatchAsync(KernelDb db, string tenant, string publication, long until,
        Func<FormattableString, FormattableString>? bind, CancellationToken token, Func<int, string>? replyTo = null,
        bool rememberDelivery = false, IReadOnlyList<string>? selectedRegistrations = null)
    {
        RequireTransaction(db, bind);
        var host = await RootPublicEventHost.ReadAsync(db, bind, token);
        if (host is { ProtectsStarts: true }) return [];
        var statements = EventStartStatements.For(db);
        var targets = await statements.ReadTargetsAsync(db, tenant, publication, selectedRegistrations, bind, token);
        RequireSource(targets[0].SourceReady);
        if (targets is [{ Registration: null }]) return [];

        var issuer = await statements.ReadIssuerAsync(db, bind, token)
            ?? throw new StoreFormatException("The public event root issuer is unavailable.");
        var prepared = new List<PreparedStart>(targets.Count);
        foreach (var target in targets)
        {
            var operation = "event/" + FoundationRootCreator.OperationDigest(publication + "/" + target.Registration);
            var name = tenant + "_" + operation;
            var actor = InstanceRef.In(InstanceRef.Spread(name, issuer.Partitions), name);
            var reference = FoundationRootCreator.ReferenceFor(issuer.Key, tenant, new(actor.Id, 1));
            var template = DurableKeyJson.Read<Contract.StartSpec>(target.Start!);
            if (host is not null && host.ActorType != template.Type)
                throw new StoreFormatException("A captured Event start differs from the installed actor type.");
            var spec = new StartSpec(template.Type, template.TypeData, template.Input, History: (History)template.History);
            var replyAddress = replyTo?.Invoke(prepared.Count);
            var creator = FoundationRootCreator.Create(actor, operation, FoundationRootCreator.OperationDigest(operation), spec, null, replyAddress);
            var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
            var (creatorHeader, input) = EncodeCreator(creator);
            var payload = DecodePayload(target.Payload, target.PayloadEscaped == true);
            var id = DurableKeyJson.Read<string>(target.EventId!);
            var (eventHeader, eventPayload, kind) = EncodeDirect(id, 1, Kinds.Event, payload, null, held: replyAddress is not null,
                new(target.Key!, target.Wait!), eventOccurrence: publication);
            if (!FitsEnvelope(creatorHeader, input, replyAddress) || !FitsEnvelope(eventHeader, eventPayload, replyAddress))
                throw new FanoutExceeded("The event's start or delivery exceeds the root envelope limit.");
            prepared.Add(new(target.Registration!, actor, reference, fingerprint,
                new(creator.InboxKey.Id, 0, creator.Kind, creatorHeader, input, null, replyAddress),
                new(PublicEventOccurrence(reference, publication, id, target.Wait!), InboxKey.FoundationOccurrenceScope,
                    kind, eventHeader, eventPayload, until, replyAddress)));
        }
        if (rememberDelivery)
            await RootPublicEventLiveWaits.RememberPublishedAsync(db, publication, prepared.Select(start => start.Event.Id).ToArray(), bind, token);
        await statements.DispatchAsync(db, tenant, publication, prepared, bind, token);
        var partitions = prepared.Select(start => start.Actor.Partition).Distinct().ToArray();
        db.InboxWrites.UnionWith(partitions);
        return partitions;
    }

    private static void RequireTransaction(KernelDb db, Func<FormattableString, FormattableString>? bind)
    {
        if (!db.UsesRootPublicEventStarts || db.Database.CurrentTransaction is null || db.Database.IsNpgsql() != (bind is not null))
            throw new StoreFormatException("Public event starts require their pinned provider transaction and store format.");
    }

    internal static FormattableString Bind(FormattableString query, Func<FormattableString, FormattableString>? bind) =>
        bind?.Invoke(query) ?? FormattableStringFactory.Create(query.Format.Replace(Source, """SELECT true AS "SourceReady" """,
            StringComparison.Ordinal), query.GetArguments());

    internal static void RequireSource(bool ready)
    {
        if (!ready) throw new StoreFormatException("The source changed while selecting public event starts.");
    }
}
