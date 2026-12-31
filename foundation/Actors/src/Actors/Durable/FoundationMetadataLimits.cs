using System.Text;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Durable;

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class FoundationMetadataLimits
{
    /// <summary>The most bytes one root message or checkpoint may hold.</summary>
    public const int PageRows = ParkLimits.PageRows;
    public const int RecoveryBytes = ParkRecoveryCredit.LimitBytes;
    public const int RootContentBytes = 16 * 1024 * 1024 - 24 * 1024;

    public const int MaxTurnSends = 10_000;
    /// <summary>Names are part of keys, and an index holds at most 1,700 bytes on SQL Server and 3,072 on MySQL.</summary>
    internal const int NameBytes = 256;
    internal const int KindBytes = 256;
    internal const int TargetBytes = NameBytes + 70;
    internal const int SenderBytes = NameBytes + 160;
    /// <summary>
    /// The id of a message that the engine issues: an actor's id, a name and what tells two messages apart. The in-memory store
    /// needs all of it, since an actor's id holds the caller's key there. A database keeps a digest, so its ids fit in 512.
    /// </summary>
    internal const int IssuedIdBytes = 2 * NameBytes + 160;
    public const int TypeDataBytes = 16 * 1_024;
    public const int MessageContentBytes = 16 * 1_024 * 1_024 - 2 * 24 * 1_024;
    internal const int StartContentBytes = MessageContentBytes - (TypeDataBytes - NameBytes);
    internal const int EventStartInputBytes = 64 * 1_024;
    public const int EventContentBytes = MessageContentBytes - 40 * 1_024 - EventStartInputBytes;

    // The default UTF-8 fallback counts an unpaired UTF-16 code unit as three bytes. The permitted
    // key paths preserve the original code units separately; ordinary text has to round-trip.
    // SQL Server ignores a space at the end when it compares, under every collation, so two names must not differ in only that.
    public static bool FitsName(string value, bool preservesCodeUnits = false) =>
        !value.EndsWith(' ') && Fits(value, NameBytes, preservesCodeUnits);

    public static bool FitsLiveWaitName(string value) => FitsName(value) && !value.Contains('\0');

    internal static bool ReservedMessageId(string id) => id.StartsWith('~') || id.StartsWith("key/", StringComparison.Ordinal);
    public static bool IsOutsideMessageId(string id) => !ReservedMessageId(id) && FitsName(id);

    internal static bool FitsKind(string value) => Fits(value, KindBytes, preservesCodeUnits: false);
    public static bool IsReservedKind(string kind) => kind.StartsWith("engine.", StringComparison.Ordinal) ||
        kind is Kinds.Start or Kinds.JobFinished or Kinds.Event or Kinds.ChildFinished;
    internal static bool IsOrdinaryKind(string kind) => FitsKind(kind) && !IsReservedKind(kind);
    internal static bool FitsTarget(string value) => Fits(value, TargetBytes, preservesCodeUnits: false);
    internal static bool FitsSender(string? value) => FitsOptional(value, SenderBytes);

    internal static void RequireKind(string value, string parameter)
    {
        if (!FitsKind(value)) throw new MetadataLimitExceeded(parameter, KindBytes);
    }

    public static bool FitsContent(string? value, int limit = MessageContentBytes) =>
        value is null || value.Length <= limit && Encoding.UTF8.GetByteCount(value) <= limit;

    internal static void RequireContent(string? value, string parameter, int limit = MessageContentBytes)
    {
        if (!FitsContent(value, limit)) throw new MetadataLimitExceeded(parameter, limit);
    }

    internal static bool FitsComposed(Message message)
    {
        var (id, scope, match) = message.InboxKey;
        var issued = message.InboxKey.HasIssuedOrigin;
        return FitsKind(message.Kind) &&
            Fits(message.Id, scope == 0 ? NameBytes : IssuedIdBytes, issued) && Fits(id, IssuedIdBytes, issued) &&
            FitsTarget(message.Target.Id) && FitsSender(message.Sender) && FitsOptional(message.ReplyTo, SenderBytes) &&
            FitsOptional(match, 64) && FitsComposedContent(message);
    }

    private static bool FitsComposedContent(Message message)
    {
        if (message.Start is not { } start) return !message.StoreStartInputOnce && FitsContent(message.Payload);

        if (!FitsName(start.Model) || !FitsContent(start.Definition, TypeDataBytes) || !FitsOptional(start.Parent, TargetBytes) ||
            !FitsOptional(start.Creation?.Intent, NameBytes) || !FitsContent(start.Input, StartContentBytes))
            return false;

        if (message.StoreStartInputOnce) return message.Payload == start.Input;
        var remaining = StartContentBytes - (start.Input is { } input ? Encoding.UTF8.GetByteCount(input) : 0);
        return FitsContent(message.Payload, remaining);
    }

    /// <summary>Whether a kept event's payload fits, also in the escaped form that a store needs for some texts.</summary>
    public static bool FitsRetainedEventPayload(string? payload) =>
        FitsContent(payload, EventContentBytes) &&
        (!RequiresEnvelope(payload) || FitsContent(DurableKeyJson.Write(payload!), EventContentBytes));

    /// <summary>Whether a text holds characters that a store cannot keep as plain text, and must escape.</summary>
    internal static bool RequiresEnvelope(string? value) =>
        value is not null && (value.Contains('\0') || DurableKeyJson.HasUnpairedSurrogate(value));

    private static bool FitsOptional(string? value, int limit) => value is null || Fits(value, limit, preservesCodeUnits: false);

    private static bool Fits(string value, int limit, bool preservesCodeUnits)
    {
        return value.Length <= limit && Encoding.UTF8.GetByteCount(value) <= limit &&
            (preservesCodeUnits || !DurableKeyJson.HasUnpairedSurrogate(value));
    }
}

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class MetadataLimitExceeded(string parameter, int limit) :
    ArgumentException($"Metadata must be representable in its text encoding and fit in {limit:N0} bytes. A name must not end with a space.", parameter)
{
    internal int LimitBytes { get; } = limit;
}
