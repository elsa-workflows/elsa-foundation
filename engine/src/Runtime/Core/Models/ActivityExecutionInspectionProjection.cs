using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Runtime-owned read model for committed inspection evidence for one concrete activity execution.
/// </summary>
internal sealed record ActivityExecutionInspectionProjection(
    string ActivityExecutionId,
    string WorkflowExecutionId,
    string ExecutableNodeId,
    string AuthoredActivityId,
    string ActivityType,
    string ActivityTypeVersion,
    ActivityExecutionStatus Status,
    long ExecutionSequence,
    DateTimeOffset ScheduledAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? LastCommittedAt,
    string? ParentActivityExecutionId,
    IReadOnlyCollection<string> OutcomeNames,
    IReadOnlyCollection<ActivityExecutionIncidentSummary> Incidents,
    IReadOnlyCollection<ActivityExecutionInspectionValueSnapshot> ValueSnapshots,
    IReadOnlyDictionary<string, string> Metadata)
{
    /// <summary>
    /// The warnings the execution raised, when its owner recorded any.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Elsa.Expressions.Core.Models.ExecutionWarning>? Warnings { get; init; }

    /// <summary>
    /// The retry that made this execution, or null for a first attempt.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActivityExecutionRetry? Retry { get; init; }
}

/// <summary>An operator's retry of a failed activity.</summary>
/// <param name="Attempt">The number of the new attempt. The first retry is attempt 2.</param>
/// <param name="ActivityExecutionId">The failed execution that was retried.</param>
/// <param name="Reason">The operator's own words.</param>
internal sealed record ActivityExecutionRetry(int Attempt, string ActivityExecutionId, string Reason);

/// <summary>
/// Lightweight runtime-owned summary for workflow-instance activity execution inspection lists.
/// </summary>
internal sealed record ActivityExecutionInspectionSummaryProjection(
    string ActivityExecutionId,
    string WorkflowExecutionId,
    string ExecutableNodeId,
    string AuthoredActivityId,
    string ActivityType,
    string ActivityTypeVersion,
    ActivityExecutionStatus Status,
    long ExecutionSequence,
    DateTimeOffset ScheduledAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? LastCommittedAt,
    string? ParentActivityExecutionId,
    IReadOnlyCollection<string> OutcomeNames,
    int IncidentCount,
    IReadOnlyDictionary<string, string> Metadata)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActivityExecutionRetry? Retry { get; init; }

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
            projection.ExecutionSequence,
            projection.ScheduledAt,
            projection.StartedAt,
            projection.CompletedAt,
            projection.LastCommittedAt,
            projection.ParentActivityExecutionId,
            projection.OutcomeNames,
            projection.Incidents.Count,
            projection.Metadata)
        { Retry = projection.Retry };
    }
}
