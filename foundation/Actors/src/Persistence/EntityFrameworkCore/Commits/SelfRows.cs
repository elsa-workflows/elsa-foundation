using System.Globalization;
using System.Text;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// Encodes and decodes the inbox rows of the messages that a workflow sends to itself, its timers among them. A row is decoded only when its id
/// proves that an owner with the store's issuer key wrote it. A row whose columns or id do not fit is refused with
/// <see cref="RootShapeRefusal"/>; a damaged envelope fails as its JSON or its base64 text does.
/// </summary>
internal static class SelfRows
{
    // A private physical envelope, scoped to issued rows. The application kind is carried inside.
    internal const long Scope = -5; // provider storage only; the Worker receives InboxKey.Issued (-1)
    private const int HeaderBytes = 24 * 1024;
    internal const string Wire = "!foundation-self/1";
    internal const string TimerWire = "!foundation-self-timer/1";
    private sealed record Header(long Revision, int Ordinal, string Kind,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? Due = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Rearmed = false);

    /// <summary>The workflow that sent itself the message with <paramref name="key"/>, or null when the key is not one of a self message.</summary>
    internal static string? Actor(InboxKey key)
    {
        if (key.Scope != -1 || key.Match is not null || !key.Id.StartsWith('c')) return null;
        var cut = key.Id.IndexOf('_');
        if (cut < 2 || !int.TryParse(key.Id.AsSpan(1, cut - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length <= 0 || length > key.Id.Length - cut - 1) return null;
        var actor = key.Id.Substring(cut + 1, length);
        var prefix = CreationAddress.Origin(actor, 1) + "#";
        return key.Id.StartsWith(prefix, StringComparison.Ordinal) && FoundationSelfSend.IsHandle(key.Id[prefix.Length..]) ? actor : null;
    }

    /// <summary>The row of <paramref name="message"/>, which carries the revision and the position at which <paramref name="actor"/> sent it.</summary>
    internal static Message Encode(FoundationSelfIssuer? issuer, string actor, Message message) => Encode(issuer, actor,
        FoundationSelfSend.AuthoredRevision(message) ?? throw new RootShapeRefusal(),
        FoundationSelfSend.AuthoredOrdinal(message) ?? throw new RootShapeRefusal(), message);

    /// <summary>
    /// The row of <paramref name="message"/>, for a caller that knows the revision and the position at which <paramref name="actor"/> sent it.
    /// A message that is not one from the workflow to itself, or whose id the issuer did not make from them, is refused. Without an issuer every
    /// message is.
    /// </summary>
    internal static Message Encode(FoundationSelfIssuer? issuer, string actor, long revision, int ordinal, Message message)
    {
        if (issuer is null || !FoundationSelfSend.IsSelfInput(message, actor, 1) ||
            message.Id != FoundationSelfSend.Issue(issuer.Handle, CreationAddress.Origin(actor, 1), revision, ordinal, message.Due)) throw new RootShapeRefusal();
        return EncodeEnvelope(message, new(revision, ordinal, message.Kind, message.Due));
    }

    /// <summary>The message of a timer that a recovery at <paramref name="revision"/> sets again.</summary>
    internal static Message EncodeTimerAgain(string actor, long revision, ParkTimerRecipe timer) =>
        EncodeEnvelope(FoundationSelfSend.Create(actor, 1, timer.Id, timer.Kind, timer.Payload, timer.Due),
            new(revision, 0, timer.Kind, timer.Due, Rearmed: true));

    private static Message EncodeEnvelope(Message message, Header envelope)
    {
        // Leave ordinary payloads verbatim, including embedded newlines. A missing separator encodes null.
        // A payload with characters that a text column cannot hold is stored as base64.
        var escaped = message.Payload is not null && (message.Payload.Contains('\0') || DurableKeyJson.HasUnpairedSurrogate(message.Payload));
        var header = (escaped ? "B" : "T") + DurableKeyJson.Write(envelope);
        if (!FoundationMetadataLimits.FitsContent(message.Payload) || Encoding.UTF8.GetByteCount(header) > HeaderBytes)
            throw new StoreException(Failure.Definite, "Encoded self input exceeds the root row budget.");
        var content = escaped ? Convert.ToBase64String(RootSelfContent.Encode(message.Payload!)) : message.Payload;
        var body = content is null ? header : string.Concat(header, "\n", content);
        // The existing writer returns the insert's sequence for same-owner handover.
        return new Message(message.InboxKey.Id, message.Target, WireOf(message.Due), body, message.Sender, Due: message.Due)
            .WithInboxScope(Scope);
    }

    /// <summary>The message in <paramref name="row"/>. Without an issuer every row is refused.</summary>
    internal static Message Decode(MessageEntity row, FoundationSelfIssuer? issuer)
    {
        var actor = row.InboxScope == Scope && row.EventMatch is null ? Actor(InboxKey.Issued(row.Id)) : null;
        if (issuer is null || row.JobGeneration != 0 || actor != row.Target || row.Sender != actor ||
            row.Payload is null || row.Start is not null || row.KeepUntil is not null || row.ReplyTo is not null)
            throw new RootShapeRefusal();
        var cut = row.Payload.IndexOf('\n');
        var header = cut < 0 ? row.Payload : row.Payload[..cut];
        var body = ReadHeader(header);
        var id = AuthenticateId(issuer, actor, row.Id, row.Kind, row.Due, body);
        var payload = cut < 0 ? null : row.Payload[(cut + 1)..];
        if (header[0] == 'B') payload = RootSelfContent.Decode(Convert.FromBase64String(payload ?? throw new RootShapeRefusal()));
        return FoundationSelfSend.Create(actor, 1, id, body.Kind, payload, body.Due);
    }

    private static Header ReadHeader(string header)
    {
        if (header.Length < 2 || header[0] is not ('B' or 'T')) throw new RootShapeRefusal();
        return DurableKeyJson.Read<Header>(header[1..]) ?? throw new RootShapeRefusal();
    }

    private static string AuthenticateId(FoundationSelfIssuer issuer, string actor, string storageId, string kind, long due, Header body)
    {
        var origin = CreationAddress.Origin(actor, 1);
        var prefix = origin + "#";
        if (!storageId.StartsWith(prefix, StringComparison.Ordinal) ||
            due != (body.Due ?? 0) || kind != WireOf(body.Due) ||
            body.Revision < 1 || body.Ordinal < 0 || body.Kind is null || !FoundationMetadataLimits.IsOrdinaryKind(body.Kind)) throw new RootShapeRefusal();
        var id = storageId[prefix.Length..];
        if (body.Rearmed
                ? body.Ordinal != 0 || body.Due is null || !FoundationSelfSend.HasTimerTag(issuer.Handle, origin, id)
                : id != FoundationSelfSend.Issue(issuer.Handle, origin, body.Revision, body.Ordinal, body.Due))
            throw new RootShapeRefusal();
        return id;
    }

    private static string WireOf(long? due) => due is not null ? TimerWire : Wire;
}
