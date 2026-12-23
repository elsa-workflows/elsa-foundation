namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>The format of the stored messages, state and journal.</summary>
internal sealed class StoreVersionEntity
{
    public int Id { get; set; }
    public int StoreSchema { get; set; }
    public int MessageProtocol { get; set; }
    public int JournalCodec { get; set; }
}

/// <summary>One share of the actors, with the node that owns it and the number that rejects writes by a previous owner.</summary>
internal sealed class PartitionEntity
{
    public int Id { get; set; }
    public string? Owner { get; set; }
    public long Epoch { get; set; }
    public long? WindowStart { get; set; }
    public long? WindowEnd { get; set; }
    public long Position { get; set; }
    public bool Died { get; set; }
    public int Backlog { get; set; }
}

/// <summary>A running node and its lease.</summary>
internal sealed class NodeEntity
{
    public string Id { get; set; } = "";
    public string ReadableStoreSchema { get; set; } = "";
    public string ReadableMessageProtocol { get; set; } = "";
    public string ReadableJournalCodec { get; set; } = "";
    public long SeenAt { get; set; }
    public long LeaseUntil { get; set; }
}

/// <summary>The current state of one actor.</summary>
internal sealed class InstanceEntity
{
    public string Id { get; set; } = "";
    public int Partition { get; set; }
    public string Model { get; set; } = "";
    public string Definition { get; set; } = "";
    public int Status { get; set; }
    public string State { get; set; } = "";
    public string? Jobs { get; set; }
    public long? NextJobGeneration { get; set; }
    public string? CustomHandles { get; set; }
    public long Revision { get; set; }
    public string? Parent { get; set; }
    public string? Fault { get; set; }
    public int History { get; set; }
    public bool Suspended { get; set; }
    public string? Children { get; set; }
    public int StateVersion { get; set; }
    public bool Retired { get; set; }
    public string? FoundationReference { get; set; }
    public string? FoundationTenant { get; set; }
    public string? FoundationHeader { get; set; }
    public long? FoundationWriteRevision { get; set; }
    public long? FoundationTerminalRevision { get; set; }
    public long? FoundationTerminalAt { get; set; }
    public byte[]? FoundationStateWire { get; set; }
    public long? FoundationParkAt { get; set; }
    public long? FoundationParkRevision { get; set; }
    public long FoundationParkGeneration { get; set; }
    public string? FoundationParkJobResult { get; set; }
    public string? FoundationParkLiveJob { get; set; }
    public string? FoundationParkClearing { get; set; }
    public string? FoundationParkClearingKind { get; set; }
    public long? FoundationParkCleared { get; set; }
}

/// <summary>A message waiting for an actor, or kept until a duplicate can no longer arrive.</summary>
internal sealed class MessageEntity
{
    public long InboxScope { get; set; }
    public string Id { get; set; } = "";
    public long JobGeneration { get; set; }
    public byte[]? EventMatch { get; set; }
    public long Seq { get; set; }
    public int Partition { get; set; }
    public string Target { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Payload { get; set; }
    public string? Sender { get; set; }
    public string? Start { get; set; }
    public long Due { get; set; }
    public long Seen { get; set; }
    public int Attempts { get; set; }
    public long Trial { get; set; }
    public long? KeepUntil { get; set; }
    public bool Done { get; set; }
    public string? ReplyTo { get; set; }
    public short? FoundationKeptBy { get; set; }
    public long? FoundationReleasedBy { get; set; }
    public byte[]? FoundationSelfContent { get; set; }
}

/// <summary>An actor waiting for an event key.</summary>
internal sealed class SubscriptionEntity
{
    public string Key { get; set; } = "";
    public string Instance { get; set; } = "";
    public string Wait { get; set; } = "";
    public int Partition { get; set; }
    public string? Start { get; set; }
}

/// <summary>An event kept for an actor that starts waiting later.</summary>
internal sealed class EventEntity
{
    public string Key { get; set; } = "";
    public string Id { get; set; } = "";
    public string? Payload { get; set; }
    public long KeepUntil { get; set; }
}

/// <summary>What one revision of an actor recorded.</summary>
internal sealed class JournalEntryEntity
{
    public int Partition { get; set; }
    public long Position { get; set; }
    public string Instance { get; set; } = "";
    public long Revision { get; set; }
    public string Entries { get; set; } = "";
}

/// <summary>How far the view projection has read a partition's journal.</summary>
internal sealed class ProjectionEntity
{
    public int Partition { get; set; }
    public long Position { get; set; }
}

/// <summary>The projected view of one actor.</summary>
internal sealed class ActorViewEntity
{
    public string Instance { get; set; } = "";
    public int Partition { get; set; }
    public long Revision { get; set; }
    public int Commits { get; set; }
}
