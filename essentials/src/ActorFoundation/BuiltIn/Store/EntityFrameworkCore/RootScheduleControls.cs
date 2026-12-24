using System.Globalization;
using System.Text.Json;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed record ScheduleControlIntent(ScheduleRootKey Key, long Revision, ScheduleControlKind Kind, string? SetHeader)
{
    private const string RecurringEventDefinition = "@recurring-event";
    private const string RecurringEventPrefix = "recurring-event/";

    internal static ScheduleControlIntent Managed(string definition, string scheduleKey, long revision,
        ScheduleControlKind kind, string? setHeader)
    {
        if (scheduleKey?.StartsWith(RecurringEventPrefix, StringComparison.Ordinal) == true)
            throw new ArgumentException("The control identity belongs to standalone recurring events.", nameof(scheduleKey));
        return new(new(definition, scheduleKey), revision, kind, setHeader);
    }

    internal static ScheduleControlIntent RecurringEvent(string eventKey, long revision, ScheduleControlKind kind, string? setHeader) =>
        new(new(RecurringEventDefinition, RecurringEventKey(eventKey)), revision, kind, setHeader);

    private static string RecurringEventKey(string eventKey)
    {
        ArgumentNullException.ThrowIfNull(eventKey);
        var separator = eventKey.IndexOf(':');
        if (separator <= 0 || separator == eventKey.Length - 1 || !FoundationMetadataLimits.FitsLiveWaitName(eventKey) ||
            eventKey[..separator].Any(char.IsWhiteSpace))
            throw new ArgumentException("A recurring event requires an ordinary qualified event key.", nameof(eventKey));
        return RecurringEventPrefix + FoundationRootCreator.OperationDigest(eventKey);
    }

    internal void Validate()
    {
        Key.Validate();
        var recurringEvent = Key.Key.StartsWith(RecurringEventPrefix, StringComparison.Ordinal);
        if (recurringEvent && (Key.Definition != RecurringEventDefinition ||
            !FoundationRootCreator.IsGeneratedReference(Key.Key[RecurringEventPrefix.Length..])))
            throw new ArgumentException("Invalid recurring event control identity.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Revision);
        if (Kind == ScheduleControlKind.Stop && SetHeader is null) return;
        if (Kind != ScheduleControlKind.Set || SetHeader is null ||
            !FoundationMetadataLimits.FitsContent(SetHeader, FoundationMetadataLimits.TypeDataBytes))
            throw new ArgumentException("Invalid schedule control header.", nameof(SetHeader));

        using var document = JsonDocument.Parse(SetHeader, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (document.RootElement is not { ValueKind: JsonValueKind.Object } header ||
            !header.TryGetProperty("Revision", out var revision) || revision.ValueKind != JsonValueKind.Number ||
            !revision.TryGetInt64(out var value) || value != Revision ||
            !header.TryGetProperty("Schedule", out var schedule) || schedule.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("The schedule header does not match its control revision.", nameof(SetHeader));

        if (recurringEvent)
        {
            if (header.TryGetProperty("Authority", out _) || header.TryGetProperty("Continuity", out _) ||
                header.TryGetProperty("Cutover", out _) ||
                !header.TryGetProperty("StartKey", out var key) || key.ValueKind != JsonValueKind.String ||
                RecurringEventKey(key.GetString()!) != Key.Key)
                throw new ArgumentException("The recurring event header does not match its event key.", nameof(SetHeader));
        }
        else if (!header.TryGetProperty("Authority", out var authority) || authority.ValueKind != JsonValueKind.String ||
                 string.IsNullOrWhiteSpace(authority.GetString()))
            throw new ArgumentException("A managed schedule header requires publication authority.", nameof(SetHeader));
    }

    internal string KindName => Kind == ScheduleControlKind.Set ? "set" : "stop";
    internal string MessageKind => Kind == ScheduleControlKind.Set ? "schedule.set" : "schedule.stop";
    internal string Operation => "schedule-control/" + Revision.ToString(CultureInfo.InvariantCulture);
    internal string Payload => SetHeader ?? Json.Write(new { Revision });
    internal string Fingerprint(string tenant, string actorType) =>
        FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new { tenant, actorType, Key.Definition, Key.Key, Revision, KindName, SetHeader }));

    internal (string Id, string Header, string? Payload, string Kind) Encode(string tenant, string actorType, string reference)
    {
        var metadata = new StoredScheduleControl(tenant, actorType, Key.Definition, Key.Key, Revision, Kind, Fingerprint(tenant, actorType));
        var (header, body, kind) = EncodeDirect(Operation, 1, MessageKind, Payload, null, held: false, scheduleControl: metadata);
        if (!FitsEnvelope(header, body))
            throw new Kernel.Durable.MetadataLimitExceeded(nameof(SetHeader), EfStore.RootContentBytes);
        return ($"{reference}/{FoundationRootCreator.OperationDigest(Operation)}/{Guid.NewGuid():N}", header, body, kind);
    }
}

internal static class RootScheduleControls
{
    internal const long InboxRetentionMilliseconds = 3_600_000;

    internal static void RequireIntent(StoredScheduleControl control, string operation, string kind, string? payload)
    {
        var intent = new ScheduleControlIntent(new(control.Definition, control.Key), control.Revision, control.Kind,
            control.Kind == ScheduleControlKind.Set ? payload : null);
        try
        {
            if (control.Tenant is not { Length: >= 1 and <= 64 } ||
                control.Tenant.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')))
                throw new ArgumentException("Invalid schedule control tenant.");
            RootScheduleInventory.RequireActorType(control.ActorType);
            intent.Validate();
        }
        catch (Exception error) when (error is ArgumentException or JsonException or NotSupportedException)
        {
            throw new StoreException(Failure.Definite, "Invalid trusted schedule control.", error);
        }
        if (operation != intent.Operation || kind != intent.MessageKind || payload != intent.Payload ||
            control.Fingerprint != intent.Fingerprint(control.Tenant, control.ActorType))
            throw new StoreException(Failure.Definite, "The trusted schedule control differs from its recorded intent.");
    }

    internal sealed record Watermark(string Tenant, string Key, string Definition, string ActorType,
        long Revision, string Kind, string Fingerprint, string? Reference)
    {
        internal ScheduleControlResult? Classify(string tenant, string actorType, ScheduleControlIntent intent, string? reference)
        {
            if (Tenant != tenant || Key != intent.Key.Key || Definition != intent.Key.Definition || ActorType != actorType ||
                Revision <= 0 || Kind is not ("set" or "stop") || Reference != reference ||
                Kind == "set" && Reference is null || !FoundationRootCreator.IsGeneratedReference(Fingerprint))
                throw new StoreFormatException("The schedule control watermark differs from its scoped identity.");
            if (Revision > intent.Revision) return new(ScheduleControlOutcome.Stale, ActorReference);
            if (Revision < intent.Revision) return null;
            return new(Kind == intent.KindName && Fingerprint == intent.Fingerprint(tenant, actorType)
                ? ScheduleControlOutcome.Duplicate : ScheduleControlOutcome.Conflict, ActorReference);
        }

        private ActorRef? ActorReference => Reference is null ? null : new(Reference);
    }

    /// <summary>
    /// The answer to a control that the key's watermark settles, or null when the control is the key's next one. Without a
    /// watermark the key can have no schedule root either.
    /// </summary>
    internal static ScheduleControlResult? Settle(Watermark? current, string tenant, string actorType, ScheduleControlIntent intent,
        string? reference)
    {
        if (current is not null) return current.Classify(tenant, actorType, intent, reference);
        if (reference is not null) throw new StoreFormatException("The schedule root has no control watermark.");
        return null;
    }

    internal static Task<Watermark?> ReadAsync(KernelDb db, string tenant, ScheduleRootKey key, CancellationToken token) =>
        RootScheduleStatements.For(db).ReadControlAsync(db, tenant, key.Key, token);

    internal static async Task WriteAsync(KernelDb db, string tenant, string actorType, ScheduleControlIntent intent, string? reference,
        Watermark? prior, CancellationToken token)
    {
        var fingerprint = intent.Fingerprint(tenant, actorType);
        var statements = RootScheduleStatements.For(db);
        var written = prior is null
            ? await statements.InsertControlAsync(db, tenant, actorType, intent, fingerprint, reference, token)
            : await statements.AdvanceControlAsync(db, tenant, actorType, intent, fingerprint, reference, prior, token);
        if (written != 1)
            throw new StoreFormatException("The schedule control watermark changed before its atomic write.");
    }
}
