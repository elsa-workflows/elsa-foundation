namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>The row the actor list shows.</summary>
internal sealed class ActorListItemEntity
{
    public string Tenant { get; set; } = "";
    public string Reference { get; set; } = "";
    public int Status { get; set; }
    public long? EndedAt { get; set; }
    public string Header { get; set; } = "";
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

/// <summary>When an actor's history last changed.</summary>
internal sealed class WorkflowHistoryEntity
{
    public string Tenant { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public long UpdatedAt { get; set; }
}

/// <summary>The outputs of an ended workflow.</summary>
internal sealed class TerminalOutputEntity
{
    public string Tenant { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public long CapturedAt { get; set; }
    public string Names { get; set; } = "";
    public byte[]? Output { get; set; }
}

/// <summary>A variable that a workflow assigned.</summary>
internal sealed class AssignmentOccurrenceEntity
{
    public string Tenant { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public int Ordinal { get; set; }
    public string Declaration { get; set; } = "";
    public string ActivityExecution { get; set; } = "";
    public long RecordedAt { get; set; }
    public int Disposition { get; set; }
}

/// <summary>The captured value of an assignment.</summary>
internal sealed class AssignmentPayloadEntity
{
    public string Tenant { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public int Ordinal { get; set; }
    public long ExpiresAt { get; set; }
    public byte[] Payload { get; set; } = [];
}

/// <summary>Who read a captured value.</summary>
internal sealed class AssignmentPayloadReadEntity
{
    public string Id { get; set; } = "";
    public string Tenant { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Revision { get; set; }
    public int Ordinal { get; set; }
    public long ReadAt { get; set; }
    public string Subject { get; set; } = "";
    public string Correlation { get; set; } = "";
}

/// <summary>The numbered journal entry that history reads.</summary>
internal sealed class SequencedJournalEntryEntity
{
    public int Partition { get; set; }
    public long Position { get; set; }
    public string Actor { get; set; } = "";
    public long Revision { get; set; }
    public long FirstSequence { get; set; }
    public long LastSequence { get; set; }
    public long EntryBytes { get; set; }
    public long RecordedAt { get; set; }
}

/// <summary>The first observation of one activity.</summary>
internal sealed class PlaybackActivityEntity
{
    public int Partition { get; set; }
    public string Actor { get; set; } = "";
    public long Position { get; set; }
    public string Activity { get; set; } = "";
    public long Ordinal { get; set; }
    public long Sequence { get; set; }
    public long Revision { get; set; }
    public int CommitOrdinal { get; set; }
    public string Observation { get; set; } = "";
    public long RecordedAt { get; set; }
    public string? Parent { get; set; }
}

/// <summary>The activities inside one composite activity.</summary>
internal sealed class PlaybackScopeEntity
{
    public int Partition { get; set; }
    public string Actor { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Activity { get; set; } = "";
    public long Ordinal { get; set; }
    public long Sequence { get; set; }
    public int Known { get; set; }
}

/// <summary>A journal entry that playback could not read.</summary>
internal sealed class PlaybackGapEntity
{
    public int Partition { get; set; }
    public string Actor { get; set; } = "";
    public long Position { get; set; }
    public long Sequence { get; set; }
}
