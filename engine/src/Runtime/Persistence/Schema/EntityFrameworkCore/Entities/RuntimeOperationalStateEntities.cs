namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;

/// <summary>Relational envelope and due/activation projections for one recurring start schedule.</summary>
internal sealed class RecurringTriggerScheduleEntity
{
    public string Id { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ScopeKeyHash { get; set; } = null!;
    public string ScheduleId { get; set; } = null!;
    public string ScheduleIdHash { get; set; } = null!;
    public string ScheduleIdOrderKey { get; set; } = null!;
    public string? ArtifactId { get; set; }
    public string? ArtifactIdHash { get; set; }
    public string? ArtifactIdOrderKey { get; set; }
    public string? ExecutableNodeId { get; set; }
    public string? StimulusType { get; set; }
    public string? StimulusHash { get; set; }
    public int Kind { get; set; }
    public string Expression { get; set; } = null!;
    public long NextOccurrenceUtcTicks { get; set; }
    public int NextOccurrenceOffsetMinutes { get; set; }
    public long CreatedAtUtcTicks { get; set; }
    public int CreatedAtOffsetMinutes { get; set; }
    public string? ActivationId { get; set; }
    public string? ActivationIdHash { get; set; }
    public string? ActivationIdOrderKey { get; set; }
    public string? SlotId { get; set; }
    public bool IsActive { get; set; }
    // The in-flight claim on the occurrence in NextOccurrence (#2198). Operational columns beside the content document,
    // as on DurableTimerEntity, so they are not part of the schema family's content.
    public string? ClaimOwnerId { get; set; }
    public long ClaimToken { get; set; }
    public long? ClaimedAtUtcTicks { get; set; }
    public int? ClaimedAtOffsetMinutes { get; set; }
    public long? VisibleAfterUtcTicks { get; set; }
    public int? VisibleAfterOffsetMinutes { get; set; }
    public int FailureCount { get; set; }
    public string ContentJson { get; set; } = null!;
    public string SchemaVersion { get; set; } = null!;
    public long Revision { get; set; }
}

/// <summary>Atomic activation projection marker for recurring schedule preparation and activation.</summary>
internal sealed class RecurringTriggerScheduleProjectionStateEntity : IActivationProjectionState
{
    public string Id { get; set; } = null!;
    public string ScopeKey { get; set; } = null!;
    public string ScopeKeyHash { get; set; } = null!;
    public string ActivationId { get; set; } = null!;
    public string ActivationIdHash { get; set; } = null!;
    public string ActivationIdOrderKey { get; set; } = null!;
    public string? ArtifactId { get; set; }
    public string? ArtifactIdHash { get; set; }
    public string? ArtifactIdOrderKey { get; set; }
    public bool IsActive { get; set; }
    public int ScheduleCount { get; set; }
    public string ProjectionFingerprint { get; set; } = null!;
    public string ScheduleIdsJson { get; set; } = null!;
    public string ScheduleFingerprintsJson { get; set; } = null!;
    public string ContentJson { get; set; } = null!;
    public string SchemaVersion { get; set; } = null!;
    public long Revision { get; set; }
}
