using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
namespace Elsa.Actors.Persistence.Schema.EntityFrameworkCore;

internal sealed class OperatorReceiptEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Until { get; set; }
}

internal sealed class ParkSkippedEventEntity
{
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    [MaxLength(KeyLength.EventKey)] public string Key { get; set; } = "";
    [MaxLength(KeyLength.Name)] public string Wait { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Event { get; set; } = "";
}

internal sealed class RetentionPolicyEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    public string ActorType { get; set; } = "";
    public long Revision { get; set; }
    public long? FinishedTicks { get; set; }
    public long? CancelledTicks { get; set; }
    public long? FaultedTicks { get; set; }
    public byte[] Authentication { get; set; } = [];
}

internal sealed class WorkerAssignmentEntity
{
    internal const string DefaultPool = "default";

    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    public int Partition { get; set; }
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    public long Creation { get; set; }
    public long Generation { get; set; }
    public string JobKey { get; set; } = "";
    public long Deadline { get; set; }
    public int OriginPartition { get; set; }
    [MaxLength(KeyLength.Actor)] public string OriginActor { get; set; } = "";
    public long OriginCreation { get; set; }
    public int? Slot { get; set; }
    public string? Worker { get; set; }
    public string? Attempt { get; set; }
    public long? LeaseUntil { get; set; }
    public int AttemptNumber { get; set; }
    public int FailedAttempts { get; set; }

    /// <summary>No worker takes the waiting job before this time.</summary>
    public long? AvailableAt { get; set; }

    /// <summary>The worker pool that runs the job.</summary>
    [MaxLength(KeyLength.Pool)] public string Pool { get; set; } = DefaultPool;
    public long? EnteredAt { get; set; }
    public long? ReceiptUntil { get; set; }
    public byte[]? ReceiptResult { get; set; }
    public string? PendingResult { get; set; }
}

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

internal sealed class NameLockEntity
{
    public int Id { get; set; }
}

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

internal sealed class NodeSignalEntity
{
    public long Id { get; set; }
    [MaxLength(KeyLength.Name)] public string Node { get; set; } = "";
    public int? Partition { get; set; }
    public string? Reply { get; set; }
}

internal sealed class PartitionEntity
{
    public int Id { get; set; }
    public string? Owner { get; set; }
    public long Epoch { get; set; }
    public long Position { get; set; }
    public bool Died { get; set; }
    public int Backlog { get; set; }
}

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

internal sealed class ChildCascadeEntity
{
    public string? Jobs { get; set; }
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public int Cursor { get; set; }
    public string Children { get; set; } = "";
}

internal sealed class DirectReceiptEntity
{
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    public long Until { get; set; }
}

internal sealed class ExclusiveStartEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Key { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
}

internal sealed class ReferenceIssuerEntity
{
    public bool Singleton { get; set; }
    public byte[] Key { get; set; } = [];
    public int PartitionCount { get; set; }
}

internal sealed class RootBirthEntity
{
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    public int Partition { get; set; }
    public long Creation { get; set; }
    public string Creator { get; set; } = "";
    public long FirstRevision { get; set; }
    public string Fingerprint { get; set; } = "";
    [MaxLength(KeyLength.Name)] public string? Executable { get; set; }
}

internal sealed class StartReceiptEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Until { get; set; }
}

internal sealed class ActorListItemEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    public int Status { get; set; }
    public long? EndedAt { get; set; }
    public string Type { get; set; } = "";
    public string Labels { get; set; } = "";
    public long? TerminalRevision { get; set; }
    public long? ParkAt { get; set; }
    public string? ParkFault { get; set; }
    public long? ParkRevision { get; set; }
    public string? ParkResolution { get; set; }

    /// <summary>The time the list sorts by, in Unix milliseconds: when the actor ended or, while it runs, when it was first listed.</summary>
    public long SortAt { get; set; }

    /// <summary>The SHA-256 hash of the definition label, by which an index finds the actors of one definition.</summary>
    public byte[]? DefinitionKey { get; set; }

    /// <summary>The SHA-256 hash of the correlation id label, by which an index finds the actors with one correlation id.</summary>
    public byte[]? CorrelationKey { get; set; }
}
