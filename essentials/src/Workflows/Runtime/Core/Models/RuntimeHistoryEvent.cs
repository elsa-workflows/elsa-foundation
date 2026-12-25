using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Observability event emitted by runtime execution. History events are not used to resume execution.
/// </summary>
public sealed class RuntimeHistoryEvent
{
    public RuntimeHistoryEvent(
        string historyEventId,
        string workflowExecutionId,
        long sequence,
        RuntimeHistoryEventCategory category,
        string name,
        DateTimeOffset occurredAt,
        string? activityExecutionId = null,
        string? executableNodeId = null,
        string? checkpointId = null,
        string? incidentId = null,
        JsonElement? payload = null,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(historyEventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (sequence < 0)
            throw new ArgumentOutOfRangeException(nameof(sequence), "History event sequence cannot be negative.");

        HistoryEventId = historyEventId;
        WorkflowExecutionId = workflowExecutionId;
        Sequence = sequence;
        Category = category;
        Name = name;
        OccurredAt = occurredAt;
        ActivityExecutionId = activityExecutionId;
        ExecutableNodeId = executableNodeId;
        CheckpointId = checkpointId;
        IncidentId = incidentId;
        Payload = payload?.Clone();
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
    }

    public string HistoryEventId { get; }
    public string WorkflowExecutionId { get; }
    public long Sequence { get; }
    /// <summary>False when the source supplied only a canonical reference time. RecordedAt remains a separate durable instant.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OccurredAtKnown { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CheckpointOrdinal { get; init; }
    public int SchemaVersion { get; init; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RuntimeHistoryAuthority Authority { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BookmarkId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AttemptId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ParentActivityExecutionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ActivityAncestryKnown { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutionScopeId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IterationId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuntimeHistoryCausation? Causation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PhysicalCommitId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? RecordedAt { get; init; }

    public RuntimeHistoryEventCategory Category { get; }
    public string Name { get; }
    public DateTimeOffset OccurredAt { get; }
    public string? ActivityExecutionId { get; }
    public string? ExecutableNodeId { get; }
    public string? CheckpointId { get; }
    public string? IncidentId { get; }
    public JsonElement? Payload { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
}

public enum RuntimeHistoryEventCategory
{
    WorkflowLifecycle,
    ActivityLifecycle,
    BookmarkLifecycle,
    ValueLifecycle,
    IncidentLifecycle,
    SchedulerLifecycle,
    OperationalLifecycle,
    DeliveryObservation
}
