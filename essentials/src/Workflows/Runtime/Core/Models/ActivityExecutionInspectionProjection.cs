using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Runtime-owned read model for committed inspection evidence for one concrete activity execution.
/// </summary>
public sealed record ActivityExecutionInspectionProjection(
    string ActivityExecutionId,
    string WorkflowExecutionId,
    string ExecutableNodeId,
    string AuthoredActivityId,
    string ActivityType,
    string ActivityTypeVersion,
    ActivityExecutionStatus Status,
    string? SubStatus,
    long ExecutionSequence,
    DateTimeOffset ScheduledAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? FirstCheckpointId,
    string? LastCheckpointId,
    DateTimeOffset? LastCommittedAt,
    ActivitySchedulingProvenance Provenance,
    IReadOnlyCollection<string> OutcomeNames,
    IReadOnlyCollection<ActivityExecutionBookmarkSummary> Bookmarks,
    IReadOnlyCollection<ActivityExecutionIncidentSummary> Incidents,
    IReadOnlyCollection<ActivityExecutionInspectionValueSnapshot> ValueSnapshots,
    IReadOnlyDictionary<string, string> Metadata,
    string? ExecutionScopeId = null,
    ActivityExecutionAttemptLineage? Attempt = null,
    string? SupersededByActivityExecutionId = null,
    DateTimeOffset? SupersededAt = null)
{
    /// <summary>
    /// The warnings the execution raised, when its owner recorded any.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Elsa.Expressions.Core.Models.ExecutionWarning>? Warnings { get; init; }

    /// <summary>The hierarchy scope containing this projection when its own execution scope is nested.</summary>
    public string? EnclosingExecutionScopeId { get; init; }
}

/// <summary>
/// Lightweight runtime-owned summary for workflow-instance activity execution inspection lists.
/// </summary>
public sealed record ActivityExecutionInspectionSummaryProjection(
    string ActivityExecutionId,
    string WorkflowExecutionId,
    string ExecutableNodeId,
    string AuthoredActivityId,
    string ActivityType,
    string ActivityTypeVersion,
    ActivityExecutionStatus Status,
    string? SubStatus,
    long ExecutionSequence,
    DateTimeOffset ScheduledAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? FirstCheckpointId,
    string? LastCheckpointId,
    DateTimeOffset? LastCommittedAt,
    ActivitySchedulingProvenance Provenance,
    IReadOnlyCollection<string> OutcomeNames,
    int BookmarkCount,
    int IncidentCount,
    IReadOnlyDictionary<string, string> Metadata,
    string? ExecutionScopeId = null,
    ActivityExecutionAttemptLineage? Attempt = null)
{
    public static ActivityExecutionInspectionSummaryProjection FromProjection(ActivityExecutionInspectionProjection projection)
    {
        ArgumentNullException.ThrowIfNull(projection);

        return new ActivityExecutionInspectionSummaryProjection(
            projection.ActivityExecutionId,
            projection.WorkflowExecutionId,
            projection.ExecutableNodeId,
            projection.AuthoredActivityId,
            projection.ActivityType,
            projection.ActivityTypeVersion,
            projection.Status,
            projection.SubStatus,
            projection.ExecutionSequence,
            projection.ScheduledAt,
            projection.StartedAt,
            projection.CompletedAt,
            projection.FirstCheckpointId,
            projection.LastCheckpointId,
            projection.LastCommittedAt,
            projection.Provenance,
            projection.OutcomeNames,
            projection.Bookmarks.Count,
            projection.Incidents.Count,
            projection.Metadata,
            projection.ExecutionScopeId,
            projection.Attempt);
    }
}
