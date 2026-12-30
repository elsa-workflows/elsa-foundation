using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
namespace Elsa.Actors.Persistence.Schema.EntityFrameworkCore;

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
    public long Position { get; set; }
    public bool Died { get; set; }
    public int Backlog { get; set; }
}

/// <summary>A running node and its lease.</summary>
internal sealed class NodeEntity
{
    [MaxLength(KeyLength.Name)] public string Id { get; set; } = "";
    public string ReadableStoreSchema { get; set; } = "";
    public string ReadableMessageProtocol { get; set; } = "";
    public string ReadableJournalCodec { get; set; } = "";
    public long SeenAt { get; set; }
    public long LeaseUntil { get; set; }

    /// <summary>How long a new start would wait on this node's host before it begins, in milliseconds, while that host is behind. 0 while it keeps up.</summary>
    public int LagMs { get; set; }
}

/// <summary>
/// What one node tells another, on a database that can't notify its clients: that a partition has new messages, or the answer to a caller that
/// waits. The other node deletes it when it reads it, and the owners that stay delete those for a node that is gone. It is a hint, so
/// nothing is lost when a node never reads it.
/// </summary>
internal sealed class NodeSignalEntity
{
    public long Id { get; set; }
    [MaxLength(KeyLength.Name)] public string Node { get; set; } = "";
    public int? Partition { get; set; }
    public string? Reply { get; set; }
}

/// <summary>
/// A lock on names that need not be rows, on a database that has no such lock for one transaction. Names share a row by their hash, and a
/// transaction adds the rows that it is the first to need.
/// </summary>
internal sealed class NameLockEntity
{
    public int Id { get; set; }
}

/// <summary>The current state of one actor.</summary>
internal sealed class InstanceEntity
{
    [MaxLength(KeyLength.Actor)] public string Id { get; set; } = "";
    public int Partition { get; set; }
    public string Model { get; set; } = "";
    public string Definition { get; set; } = "";
    public int Status { get; set; }
    public string State { get; set; } = "";
    public string? Jobs { get; set; }
    public long? NextJobGeneration { get; set; }
    public string? CustomHandles { get; set; }
    public long Revision { get; set; }
    [MaxLength(KeyLength.Actor)] public string? Parent { get; set; }
    public string? Fault { get; set; }
    public int History { get; set; }
    public bool Suspended { get; set; }
    public string? Children { get; set; }
    public int StateVersion { get; set; }
    public bool Retired { get; set; }

    /// <summary>When the last rows of a deleted run may go. Null while it is not deleted, and for a run that a schedule started.</summary>
    public long? KeepUntil { get; set; }

    public string? Reference { get; set; }
    public string? Tenant { get; set; }
    public string? Header { get; set; }
    public long? WriteRevision { get; set; }
    public long? TerminalRevision { get; set; }
    public long? TerminalAt { get; set; }
    public byte[]? StateWire { get; set; }
    public long? ParkAt { get; set; }
    public long? ParkRevision { get; set; }
    public string? ParkJobResult { get; set; }
    public string? ParkClearing { get; set; }
    public string? ParkClearingKind { get; set; }
    public long? ParkCleared { get; set; }
}

/// <summary>A message waiting for an actor, or kept until a duplicate can no longer arrive.</summary>
internal sealed class MessageEntity
{
    public long InboxScope { get; set; }
    [MaxLength(KeyLength.Message)] public string Id { get; set; } = "";
    public long JobGeneration { get; set; }
    public byte[]? EventMatch { get; set; }
    public long Seq { get; set; }
    public int Partition { get; set; }
    [MaxLength(KeyLength.Actor)] public string Target { get; set; } = "";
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
    public short? KeptBy { get; set; }
}

/// <summary>An actor waiting for an event key.</summary>
internal sealed class SubscriptionEntity
{
    [MaxLength(KeyLength.EventKey)] public string Key { get; set; } = "";
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    [MaxLength(KeyLength.Name)] public string Wait { get; set; } = "";
    public int Partition { get; set; }
    /// <summary>The tenant of a wait that also receives earlier events. The next four are set with it.</summary>
    [MaxLength(KeyLength.Tenant)] public string? Tenant { get; set; }
    public string? Registration { get; set; }
    public long? RetainFrom { get; set; }
    public long? CatchAfter { get; set; }
    /// <summary>The last earlier event to look at. Null once the wait has caught up.</summary>
    public long? CatchThrough { get; set; }
}

/// <summary>What one revision of an actor recorded.</summary>
internal sealed class JournalEntryEntity
{
    public int Partition { get; set; }
    public long Position { get; set; }
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    public long Revision { get; set; }
    public string Entries { get; set; } = "";
    /// <summary>The number of the row's first entry in its actor's history. Null on a deletion marker, as the next three are.</summary>
    public long? FirstSequence { get; set; }
    public long? LastSequence { get; set; }
    public long? EntryBytes { get; set; }
    public long? RecordedAt { get; set; }
}
