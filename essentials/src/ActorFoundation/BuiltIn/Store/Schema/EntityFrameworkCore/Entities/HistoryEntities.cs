using System.ComponentModel.DataAnnotations;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>The row the actor list shows.</summary>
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

/// <summary>The outputs of an ended workflow.</summary>
internal sealed class TerminalOutputEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public long CapturedAt { get; set; }
    public string Names { get; set; } = "";
    public byte[]? Output { get; set; }
}

/// <summary>A value that a turn recorded: a step's input or output, or a write to a workflow variable.</summary>
internal sealed class RecordedValueEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public int Ordinal { get; set; }
    public int Kind { get; set; }
    public string Key { get; set; } = "";
    public string ActivityExecution { get; set; } = "";
    public long RecordedAt { get; set; }
    public int Status { get; set; }
    public int Size { get; set; }
    public long? ExpiresAt { get; set; }
    public byte[]? Payload { get; set; }
}

/// <summary>Who read a recorded value.</summary>
internal sealed class RecordedValueReadEntity
{
    [MaxLength(KeyLength.Guid)] public string Id { get; set; } = "";
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public int Ordinal { get; set; }
    public long ReadAt { get; set; }
    public string Subject { get; set; } = "";
    public string Correlation { get; set; } = "";
}

/// <summary>The first observation of one activity.</summary>
internal sealed class PlaybackActivityEntity
{
    public int Partition { get; set; }
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    [MaxLength(KeyLength.Activity)] public string Activity { get; set; } = "";
    public long Ordinal { get; set; }
    public long Sequence { get; set; }
    public long Revision { get; set; }
    public int CommitOrdinal { get; set; }
    public string Observation { get; set; } = "";
    public long RecordedAt { get; set; }
    public string? Parent { get; set; }
}

/// <summary>An activity inside a composite activity, at any depth. The scope '' lists activities whose path to the root is unknown.</summary>
internal sealed class PlaybackScopeEntity
{
    public int Partition { get; set; }
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    [MaxLength(KeyLength.Activity)] public string Scope { get; set; } = "";
    public long Sequence { get; set; }
    /// <summary>The place in the scope, from 1. The composite activity itself comes first and has no row.</summary>
    public long Ordinal { get; set; }
}

/// <summary>A journal entry that playback could not read.</summary>
internal sealed class PlaybackGapEntity
{
    public int Partition { get; set; }
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    public long Sequence { get; set; }
}
