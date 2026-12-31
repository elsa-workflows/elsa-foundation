namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// Encodes and decodes the inbox rows of the messages between a workflow and its children: what a parent sends to a child, the result that a child
/// reports to its parent, and the reminder by which a workflow that ended goes on ending its children. A row whose columns or id do not fit
/// is refused with a definite <see cref="StoreException"/>; a damaged envelope fails as its JSON does.
/// </summary>
internal static class ChildRows
{
    /// <summary>What the envelope of every message between a workflow and its children starts with, the reminder to end its children included.</summary>
    internal const string WirePrefix = "!engine-child-";
    private const string NoticePrefix = WirePrefix + "notice/1:";
    internal const string InputPrefix = WirePrefix + "input/1:";
    internal const string CascadeWire = WirePrefix + "cascade/1";
    private sealed record StoredNotice(string Id, string Payload, bool Final);
    private sealed record StoredInput(string Id, string Kind, string? Payload);

    /// <summary>The id of the row that holds the message <paramref name="id"/> for the workflow with <paramref name="reference"/>.</summary>
    internal static string Occurrence(string reference, string id) =>
        reference + "/child/" + FoundationRootCreator.OperationDigest(id);

    /// <summary>Whether <paramref name="message"/> is a parent's order to its child to end.</summary>
    internal static bool IsTerminate(Message message) => message.FoundationRootChildInput && message.Kind == Kinds.Terminate;

    /// <summary>
    /// The message in <paramref name="row"/>, or null when its envelope is not one of a message between a workflow and its children. A row with
    /// such an envelope that does not fit is refused.
    /// </summary>
    /// <param name="reference">The reference of the workflow that the row is for.</param>
    internal static Message? TryDecode(MessageEntity row, string reference) =>
        IsNotice(row.Start) ? DecodeNotice(row, reference) :
        IsInput(row.Start) ? DecodeInput(row, reference) :
        row.Start == CascadeWire ? DecodeCascade(row, reference) : null;

    private static bool IsInput(string? header) =>
        header?.StartsWith(InputPrefix, StringComparison.Ordinal) == true;

    /// <summary>The envelope under which a parent's message to its child is stored.</summary>
    internal static string EncodeInput(Message input)
    {
        var storedInput = InputPrefix + DurableKeyJson.Write(new StoredInput(input.Id, input.Kind, input.Payload));
        if (!RootAdmissionWire.FitsEnvelope(storedInput, null))
            throw new StoreException(Failure.Definite, "The child input exceeds its storage budget.");
        return storedInput;
    }

    private static Message DecodeInput(MessageEntity row, string reference)
    {
        var stored = DurableKeyJson.Read<StoredInput>(row.Start![InputPrefix.Length..]);
        if (row.InboxScope != InboxKey.OccurrenceScope || row.Kind != stored.Kind ||
            !(FoundationMetadataLimits.IsOrdinaryKind(stored.Kind) || stored.Kind == Kinds.Terminate && stored.Payload is null) ||
            !FoundationSelfSend.IsHandle(stored.Id) ||
            row.Sender is null || row.JobGeneration != 0 || row.Due != 0 || row.KeepUntil is not null ||
            row.ReplyTo is not null || row.Payload is not null || row.Id != Occurrence(reference, stored.Id))
            throw new StoreException(Failure.Definite, "Invalid child input.");
        return (new Message(stored.Id, new(row.Target), stored.Kind, stored.Payload, row.Sender, TargetCreation: 1, SenderCreation: 1)
            { ActorAuthored = stored.Kind != Kinds.Terminate, FoundationRootChildInput = true, StorageId = row.Id })
            .WithInboxScope(InboxKey.OccurrenceScope);
    }

    private static bool IsNotice(string? header) =>
        header?.StartsWith(NoticePrefix, StringComparison.Ordinal) == true;

    /// <summary>The envelope under which the result that a child reports to its parent is stored.</summary>
    internal static string EncodeNotice(Message notice, bool final)
    {
        var stored = NoticePrefix + DurableKeyJson.Write(new StoredNotice(notice.Id, notice.Payload!, final));
        if (!RootAdmissionWire.FitsEnvelope(stored, null))
            throw new StoreException(Failure.Definite, "The child result exceeds its storage budget.");
        return stored;
    }

    private static Message DecodeNotice(MessageEntity row, string reference)
    {
        var stored = DurableKeyJson.Read<StoredNotice>(row.Start![NoticePrefix.Length..]);
        var notice = DurableKeyJson.Read<FoundationChildNotice>(stored.Payload);
        if (row.InboxScope != InboxKey.OccurrenceScope || row.Kind != Kinds.ChildFinished || row.Sender != notice.Child ||
            row.JobGeneration != 0 || row.Due != 0 || row.KeepUntil is not null || row.ReplyTo is not null || row.Payload is not null ||
            notice.Creation != 1 || notice.Status is not (InstanceStatus.Finished or InstanceStatus.Faulted or InstanceStatus.Cancelled) ||
            stored.Final != notice.Final || !notice.Final && notice.Status != InstanceStatus.Faulted ||
            !CreationProtocol.IsTerminalHandle(stored.Id, CreationAddress.Origin(notice.Child, 1)) ||
            row.Id != Occurrence(reference, stored.Id))
            throw new StoreException(Failure.Definite, "Invalid child notice.");
        return (new Message(stored.Id, new(row.Target), Kinds.ChildFinished, stored.Payload,
            row.Sender, TargetCreation: 1, SenderCreation: 1) { FoundationRootChildNotice = true, StorageId = row.Id })
            .WithInboxScope(InboxKey.OccurrenceScope);
    }

    /// <summary>What the row id of every reminder to end its children starts with, for the workflow with <paramref name="reference"/>.</summary>
    internal static string CascadeIdPrefix(string reference) => reference + "/child/cascade/";

    /// <summary>The row id of the reminder that goes on at <paramref name="cursor"/> for the end at <paramref name="revision"/>.</summary>
    internal static string CascadeId(string reference, long revision, int cursor) =>
        CascadeIdPrefix(reference) + FormattableString.Invariant($"{revision}.{cursor}");

    private static Message DecodeCascade(MessageEntity row, string reference)
    {
        if (row.Kind != Kinds.Cascade || row.Sender != row.Target || row.InboxScope != InboxKey.OccurrenceScope ||
            !row.Id.StartsWith(CascadeIdPrefix(reference), StringComparison.Ordinal) || row.Due != 0 ||
            row.Payload is not null || row.KeepUntil is not null || row.ReplyTo is not null || row.JobGeneration != 0)
            throw new StoreException(Failure.Definite, "Invalid child cascade control.");
        return new Message(row.Id, new(row.Target), Kinds.Cascade, Sender: row.Sender, TargetCreation: 1, SenderCreation: 1)
            .WithInboxScope(InboxKey.OccurrenceScope);
    }
}
