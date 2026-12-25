using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kernel.Durable;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Hosting;

/// <summary>How a root creator and a direct message are written into their inbox row. Every store writes the same text.</summary>
internal static class RootAdmissionWire
{
    private static readonly JsonSerializerOptions OperatorJson = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    internal static Contract.OperatorCommand? ReadOperatorCommand(string payload)
    {
        try { return JsonSerializer.Deserialize<Contract.OperatorCommand>(payload, OperatorJson); }
        catch (JsonException) { return null; }
    }

    internal const string CreatorPrefix = "!kernel-root/1:";
    internal const string DirectPrefix = "!kernel-direct/1:";
    internal const string HeldDirectPrefix = "!kernel-held-direct/1:";
    internal const string AuthoredEventDirectPrefix = "!kernel-authored-event/1:";
    internal const string PublicEventDirectPrefix = "!kernel-public-event/1:";
    internal const string HeldPublicEventDirectPrefix = "!kernel-held-public-event/1:";
    internal const string KeyedDirectPrefix = "!kernel-keyed-direct/1:";
    internal const string HeldKeyedDirectPrefix = "!kernel-held-keyed-direct/1:";

    internal static string AuthoredEventOccurrence(string reference, string id, string wait) =>
        $"{reference}/{FoundationRootCreator.OperationDigest(id)}/{FoundationRootCreator.OperationDigest(wait)}";

    internal static string PublicEventOccurrence(string reference, string publication, string id, string wait) =>
        AuthoredEventOccurrence(reference, DurableKeyJson.Write(new[] { publication, id }), wait);

    internal sealed record StoredRoot(string Id, StartSpec Spec, bool EscapedInput, bool ExplicitZeroDue = false);
    internal sealed record StoredEventWait(string Key, string Wait);
    internal sealed record StoredScheduleControl(string Tenant, string ActorType, string Definition, string Key, long Revision,
        Contract.ScheduleControlKind Kind, string Fingerprint);
    internal sealed record StoredDirect(string Operation, long Creation, bool EscapedPayload, bool ExplicitZeroDue, string? EscapedKind = null)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StoredEventWait? EventWait { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EventOccurrence { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StoredScheduleControl? ScheduleControl { get; init; }
    }

    // KeepFor shortens only the operator receipt. Other deliveries restored or cleared by
    // this command receive the ordinary outside-message window at settlement.
    internal static (long ReceiptMs, long ParkMs) OperatorWindows(TimeSpan deduplicationWindow, TimeSpan? keepFor) =>
        ((long)ReceiptWindow(deduplicationWindow, keepFor).TotalMilliseconds, (long)deduplicationWindow.TotalMilliseconds);

    internal static TimeSpan ReceiptWindow(TimeSpan deduplicationWindow, TimeSpan? keepFor)
    {
        var window = keepFor is { } requested && requested < deduplicationWindow ? requested : deduplicationWindow;
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);
        return window;
    }

    internal static (string Header, string? Payload) EncodeCreator(Message creator)
    {
        // Keep the input raw when it can travel as text. The reversible envelope also carries every UTF-16 code unit.
        var spec = creator.Start!;
        var escaped = FoundationMetadataLimits.RequiresEnvelope(spec.Input);
        var storedSpec = escaped ? spec : spec with { Input = null };
        return (CreatorPrefix + DurableKeyJson.Write(new StoredRoot(creator.Id, storedSpec, escaped, creator.Due == 0)),
            escaped ? null : spec.Input);
    }

    internal static (string Header, string? Payload, string Kind) EncodeDirect(string id, long creation, string kind, string? payload,
        long? due, bool held, StoredEventWait? eventWait = null, StoredScheduleControl? scheduleControl = null, string? eventOccurrence = null, bool keyed = false) =>
        EncodeDirect(id, creation, kind, EncodePayload(payload), due, held, eventWait, scheduleControl, eventOccurrence, keyed);

    internal static (string Header, string? Payload, string Kind) EncodeDirect(string id, long creation, string kind,
        (string? Text, bool Escaped) stored, long? due, bool held, StoredEventWait? eventWait = null,
        StoredScheduleControl? scheduleControl = null, string? eventOccurrence = null, bool keyed = false)
    {
        var (storedPayload, escaped) = stored;
        var escapedKind = kind.Contains('\0') ? kind : null;
        var prefix = (eventOccurrence is not null, keyed, held) switch
        {
            (true, _, true) => HeldPublicEventDirectPrefix,
            (true, _, false) => PublicEventDirectPrefix,
            (_, true, true) => HeldKeyedDirectPrefix,
            (_, true, false) => KeyedDirectPrefix,
            (_, false, true) => HeldDirectPrefix,
            _ => DirectPrefix
        };
        var header = new StoredDirect(id, creation, escaped, due == 0, escapedKind)
            { EventWait = eventWait, ScheduleControl = scheduleControl, EventOccurrence = eventOccurrence };
        return (prefix + DurableKeyJson.Write(header), storedPayload, escapedKind is null ? kind : "input");
    }

    /// <summary>Whether an occurrence is one that admitting <paramref name="operation"/> to this workflow writes.</summary>
    internal static bool MatchesOccurrence(string reference, string operation, string occurrence, bool retentionDelete = false,
        bool keyed = false, string? admittedDigest = null)
    {
        if (!FoundationRootCreator.IsGeneratedReference(reference) || operation is null) return false;
        if (retentionDelete
            ? !operation.StartsWith(OperatorEnvelope.RetentionOperationPrefix, StringComparison.Ordinal) ||
                !FoundationRootCreator.IsGeneratedReference(operation[OperatorEnvelope.RetentionOperationPrefix.Length..])
            : keyed ? !operation.StartsWith("key/", StringComparison.Ordinal) || !FoundationRootCreator.IsGeneratedReference(operation[4..])
                : !FoundationMetadataLimits.IsOutsideMessageId(operation))
            return false;
        var prefix = $"{reference}/{admittedDigest ?? FoundationRootCreator.OperationDigest(operation)}/";
        if (occurrence.Length != prefix.Length + 32 || !occurrence.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var suffix = occurrence.AsSpan(prefix.Length);
        // Admission emits a lowercase, unhyphenated version-4 GUID.
        return suffix[12] == '4' && "89ab".Contains(suffix[16]) && suffix.IndexOfAnyExcept("0123456789abcdef") < 0;
    }

    internal static bool FitsEnvelope(string header, string? payload, string? replyTo = null) =>
        Encoding.UTF8.GetByteCount(header) + (payload is null ? 0L : Encoding.UTF8.GetByteCount(payload)) +
        (replyTo is null ? 0 : Encoding.UTF8.GetByteCount(replyTo)) <= FoundationMetadataLimits.RootContentBytes;

    internal static (string? Text, bool Escaped) EncodePayload(string? payload) =>
        FoundationMetadataLimits.RequiresEnvelope(payload) ? (DurableKeyJson.Write(payload!), true) : (payload, false);

    internal static string? DecodePayload(string? text, bool escaped) =>
        escaped ? DurableKeyJson.Read<string>(text!) : text;
}
