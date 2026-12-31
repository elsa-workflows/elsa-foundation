using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Actors.Storage;
using Elsa.Actors.Durable;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Admissions;

/// <summary>How a root creator and a direct message are written into their inbox row. Every store writes the same text.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class RootAdmissionWire
{
    private static readonly JsonSerializerOptions OperatorJson = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public static ActorCore.OperatorCommand? ReadOperatorCommand(string payload)
    {
        try { return JsonSerializer.Deserialize<ActorCore.OperatorCommand>(payload, OperatorJson); }
        catch (JsonException) { return null; }
    }

    internal const string CreatorPrefix = "!engine-root/1:";
    internal const string DirectPrefix = "!engine-direct/1:";
    internal const string HeldDirectPrefix = "!engine-held-direct/1:";
    internal const string AuthoredEventDirectPrefix = "!engine-authored-event/1:";
    internal const string PublicEventDirectPrefix = "!engine-public-event/1:";
    internal const string HeldPublicEventDirectPrefix = "!engine-held-public-event/1:";

    internal static string AuthoredEventOccurrence(string reference, string id, string wait) =>
        $"{reference}/{FoundationRootCreator.OperationDigest(id)}/{FoundationRootCreator.OperationDigest(wait)}";

    public static string PublicEventOccurrence(string reference, string publication, string id, string wait) =>
        AuthoredEventOccurrence(reference, DurableKeyJson.Write(new[] { publication, id }), wait);

    internal sealed record StoredRoot(string Id, StartSpec Spec, bool EscapedInput, bool ExplicitZeroDue = false);
    public sealed record StoredEventWait(string Key, string Wait);
    public enum StoredScheduleControlKind { Set = 0, Stop = 1 }
    public sealed record StoredScheduleControl(string Tenant, string ActorType, string Definition, string Key, long Revision,
        StoredScheduleControlKind Kind, string Fingerprint);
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

    public static TimeSpan ReceiptWindow(TimeSpan deduplicationWindow, TimeSpan? keepFor)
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

    public static (string Header, string? Payload, string Kind) EncodeDirect(string id, long creation, string kind, string? payload,
        long? due, bool held, StoredEventWait? eventWait = null, StoredScheduleControl? scheduleControl = null, string? eventOccurrence = null) =>
        EncodeDirect(id, creation, kind, EncodePayload(payload), due, held, eventWait, scheduleControl, eventOccurrence);

    public static (string Header, string? Payload, string Kind) EncodeDirect(string id, long creation, string kind,
        (string? Text, bool Escaped) stored, long? due, bool held, StoredEventWait? eventWait = null,
        StoredScheduleControl? scheduleControl = null, string? eventOccurrence = null)
    {
        var (storedPayload, escaped) = stored;
        var escapedKind = kind.Contains('\0') ? kind : null;
        var prefix = (eventOccurrence is not null, held) switch
        {
            (true, true) => HeldPublicEventDirectPrefix,
            (true, false) => PublicEventDirectPrefix,
            (false, true) => HeldDirectPrefix,
            _ => DirectPrefix
        };
        var header = new StoredDirect(id, creation, escaped, due == 0, escapedKind)
            { EventWait = eventWait, ScheduleControl = scheduleControl, EventOccurrence = eventOccurrence };
        return (prefix + DurableKeyJson.Write(header), storedPayload, escapedKind is null ? kind : "input");
    }

    /// <summary>Whether an occurrence is one that admitting <paramref name="operation"/> to this workflow writes.</summary>
    internal static bool MatchesOccurrence(string reference, string operation, string occurrence, string? admittedDigest = null)
    {
        if (!FoundationRootCreator.IsGeneratedReference(reference) || operation is null || !FoundationMetadataLimits.IsOutsideMessageId(operation))
            return false;
        var prefix = $"{reference}/{admittedDigest ?? FoundationRootCreator.OperationDigest(operation)}/";
        if (occurrence.Length != prefix.Length + 32 || !occurrence.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var suffix = occurrence.AsSpan(prefix.Length);
        // Admission emits a lowercase, unhyphenated version-4 GUID.
        return suffix[12] == '4' && "89ab".Contains(suffix[16]) && suffix.IndexOfAnyExcept("0123456789abcdef") < 0;
    }

    public static bool FitsEnvelope(string header, string? payload, string? replyTo = null) =>
        Encoding.UTF8.GetByteCount(header) + (payload is null ? 0L : Encoding.UTF8.GetByteCount(payload)) +
        (replyTo is null ? 0 : Encoding.UTF8.GetByteCount(replyTo)) <= FoundationMetadataLimits.RootContentBytes;

    public static (string? Text, bool Escaped) EncodePayload(string? payload) =>
        FoundationMetadataLimits.RequiresEnvelope(payload) ? (DurableKeyJson.Write(payload!), true) : (payload, false);

    public static string? DecodePayload(string? text, bool escaped) =>
        escaped ? DurableKeyJson.Read<string>(text!) : text;
}
