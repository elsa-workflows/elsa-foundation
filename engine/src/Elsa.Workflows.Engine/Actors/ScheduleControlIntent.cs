using System.Globalization;
using System.Text.Json;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Core;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>A schedule's host-owned key, qualified by the tenant on every store access.</summary>
internal readonly record struct ScheduleRootKey(string Definition, string Key)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Definition) || string.IsNullOrWhiteSpace(Key) ||
            !FoundationMetadataLimits.FitsLiveWaitName(Definition) || !FoundationMetadataLimits.FitsLiveWaitName(Key))
            throw new ArgumentException("Invalid schedule root identity.");
    }

    // Creator operations are local to each generated root. The inventory row owns deduplication by key.
    internal string CreatorOperation => "schedule/" + FoundationRootCreator.OperationDigest(Key);

    /// <summary>The start of the actor name of every schedule root of the tenant.</summary>
    internal static string NamePrefix(string tenant) => tenant + "_schedule_";
}

/// <summary>One trusted Set or Stop of a schedule at a revision, and the message that carries it to the schedule actor.</summary>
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

    internal ScheduleControlMark Mark(string tenant, string actorType, string? reference) =>
        new(tenant, Key.Key, Key.Definition, actorType, Revision, KindName, Fingerprint(tenant, actorType), reference);

    internal ScheduleControlMessage Encode(string tenant, string actorType, string reference)
    {
        var metadata = new StoredScheduleControl(tenant, actorType, Key.Definition, Key.Key, Revision, Kind, Fingerprint(tenant, actorType));
        var (header, body, kind) = EncodeDirect(Operation, 1, MessageKind, Payload, null, held: false, scheduleControl: metadata);
        if (!FitsEnvelope(header, body))
            throw new Elsa.Workflows.Engine.Durable.MetadataLimitExceeded(nameof(SetHeader), FoundationMetadataLimits.RootContentBytes);
        return new($"{reference}/{FoundationRootCreator.OperationDigest(Operation)}/{Guid.NewGuid():N}", header, body, kind);
    }

    /// <summary>Checks that a stored control message still says what its recorded intent says.</summary>
    internal static void RequireStored(StoredScheduleControl control, string operation, string kind, string? payload)
    {
        var intent = new ScheduleControlIntent(new(control.Definition, control.Key), control.Revision, control.Kind,
            control.Kind == ScheduleControlKind.Set ? payload : null);
        try
        {
            if (control.Tenant is not { Length: >= 1 and <= 64 } ||
                control.Tenant.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')))
                throw new ArgumentException("Invalid schedule control tenant.");
            RootSchedules.RequireActorType(control.ActorType);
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
}
