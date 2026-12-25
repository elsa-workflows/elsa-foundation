using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // A private physical envelope, scoped to issued rows. The application kind is carried inside.
    internal const long RootSelfScope = -5; // provider storage only; the Worker receives InboxKey.Issued (-1)
    internal const int RootSelfHeaderBytes = 24 * 1024;
    internal const string RootSelfWire = "!foundation-self/1";
    internal const string RootSelfTimerWire = "!foundation-self-timer/1";
    private sealed record RootSelfHeader(long Revision, int Ordinal, string Kind,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? Due = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Rearmed = false);
    internal FoundationSelfIssuer? RootSelfIssuer { get; private set; }

    /// <summary>Reads the store's issuer key, which every owner needs before it binds a partition.</summary>
    internal async Task PrepareOwnerAsync(CancellationToken token)
    {
        await using var db = create();
        if (!db.Database.IsNpgsql() && !db.Database.IsSqlite())
            throw new StoreFormatException("The store of an owner needs PostgreSQL or SQLite.");
        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        if (pinned is null && db.Database.IsNpgsql()) await RequireStoreVersionsAsync(db, token);
        var key = db.Database.IsNpgsql()
            ? await PostgresRootAdmission.ReadRootIssuerKeyAsync(db, token) : await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token);
        lock (_workerBinding)
        {
            if (_ordinaryRoots is not null)
                throw new InvalidOperationException("The root owner is already bound.");
            RootSelfIssuer = new(seed => FoundationSelfSend.Handle(key, seed));
            RootJobHandle = seed => FoundationSelfSend.Handle(key, seed);
            if (ProtectChildBirths is not null) _rootChildIssuanceKey = key;
            _takesAttachedTestRuns = true;
            _rootChildReference = (tenant, address) => FoundationRootCreator.ReferenceFor(key, tenant, address);
            _rootChildMessageHandle = seed => FoundationSelfSend.Handle(key, "child-" + seed);
        }
    }

    private static string? SelfActor(InboxKey key)
    {
        if (key.Scope != -1 || key.Match is not null || !key.Id.StartsWith('c')) return null;
        var cut = key.Id.IndexOf('_');
        if (cut < 2 || !int.TryParse(key.Id.AsSpan(1, cut - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length <= 0 || length > key.Id.Length - cut - 1) return null;
        var actor = key.Id.Substring(cut + 1, length);
        var prefix = CreationProtocol.Origin(actor, 1) + "#";
        return key.Id.StartsWith(prefix, StringComparison.Ordinal) && FoundationSelfSend.IsHandle(key.Id[prefix.Length..]) ? actor : null;
    }

    internal Message EncodeRootSelf(string actor, long revision, int ordinal, Message m)
    {
        if (RootSelfIssuer is null || !FoundationSelfSend.IsSelfInput(m, actor, 1) ||
            m.Id != FoundationSelfSend.Issue(RootSelfIssuer.Handle, CreationProtocol.Origin(actor, 1), revision, ordinal, m.Due)) throw RootShape();
        return EncodeRootSelfEnvelope(m, new(revision, ordinal, m.Kind, m.Due));
    }

    /// <summary>The message of a timer that a recovery at <paramref name="revision"/> sets again.</summary>
    internal static Message EncodeTimerAgain(string actor, long revision, ParkTimerRecipe timer) =>
        EncodeRootSelfEnvelope(FoundationSelfSend.Create(actor, 1, timer.Id, timer.Kind, timer.Payload, timer.Due),
            new(revision, 0, timer.Kind, timer.Due, Rearmed: true));

    private static Message EncodeRootSelfEnvelope(Message message, RootSelfHeader envelope)
    {
        // Leave ordinary payloads verbatim, including embedded newlines. A missing separator encodes null.
        // A payload with characters that a text column cannot hold is stored as base64.
        var escaped = message.Payload is not null && (message.Payload.Contains('\0') || DurableKeyJson.HasUnpairedSurrogate(message.Payload));
        var header = (escaped ? "B" : "T") + DurableKeyJson.Write(envelope);
        if (!FoundationMetadataLimits.FitsContent(message.Payload) || Encoding.UTF8.GetByteCount(header) > RootSelfHeaderBytes)
            throw new StoreException(Failure.Definite, "Encoded self input exceeds the root row budget.");
        var content = escaped ? Convert.ToBase64String(RootSelfContent.Encode(message.Payload!)) : message.Payload;
        var body = content is null ? header : string.Concat(header, "\n", content);
        // The existing writer returns the insert's sequence for same-owner handover.
        return new Message(message.InboxKey.Id, message.Target, SelfWire(message.Due), body, message.Sender, Due: message.Due)
            .WithInboxScope(RootSelfScope);
    }

    internal static Message DecodeRootSelf(MessageEntity row, FoundationSelfIssuer? issue)
    {
        var actor = row.InboxScope == RootSelfScope && row.EventMatch is null ? SelfActor(InboxKey.Issued(row.Id)) : null;
        if (issue is null || row.JobGeneration != 0 || actor != row.Target || row.Sender != actor ||
            row.Payload is null || row.Start is not null || row.KeepUntil is not null || row.ReplyTo is not null)
            throw RootShape();
        var cut = row.Payload.IndexOf('\n');
        var header = cut < 0 ? row.Payload : row.Payload[..cut];
        var body = ReadRootSelfHeader(header);
        var id = AuthenticateRootSelfId(issue, actor, row.Id, row.Kind, row.Due, body);
        var payload = cut < 0 ? null : row.Payload[(cut + 1)..];
        if (header[0] == 'B') payload = RootSelfContent.Decode(Convert.FromBase64String(payload ?? throw RootShape()));
        return FoundationSelfSend.Create(actor, 1, id, body.Kind, payload, body.Due);
    }

    private static RootSelfHeader ReadRootSelfHeader(string header)
    {
        if (header.Length < 2 || header[0] is not ('B' or 'T')) throw RootShape();
        return DurableKeyJson.Read<RootSelfHeader>(header[1..]) ?? throw RootShape();
    }

    private static string AuthenticateRootSelfId(FoundationSelfIssuer issue, string actor, string storageId, string kind, long due,
        RootSelfHeader body)
    {
        var origin = CreationProtocol.Origin(actor, 1);
        var prefix = origin + "#";
        if (!storageId.StartsWith(prefix, StringComparison.Ordinal) ||
            due != (body.Due ?? 0) || kind != SelfWire(body.Due) ||
            body.Revision < 1 || body.Ordinal < 0 || body.Kind is null || !FoundationMetadataLimits.IsOrdinaryKind(body.Kind)) throw RootShape();
        var id = storageId[prefix.Length..];
        if (body.Rearmed
                ? body.Ordinal != 0 || body.Due is null || !FoundationSelfSend.HasTimerTag(issue.Handle, origin, id)
                : id != FoundationSelfSend.Issue(issue.Handle, origin, body.Revision, body.Ordinal, body.Due))
            throw RootShape();
        return id;
    }

    private static string SelfWire(long? due) =>
        due is not null ? RootSelfTimerWire : RootSelfWire;
}
