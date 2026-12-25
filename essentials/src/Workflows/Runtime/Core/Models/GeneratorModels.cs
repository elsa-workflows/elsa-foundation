namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// One emission from an in-workflow generator activity.
/// </summary>
public sealed class GeneratedEvent
{
    public GeneratedEvent(
        string generatedEventId,
        string workflowExecutionId,
        string generatorActivityExecutionId,
        string? branchId,
        string name,
        long sequence,
        DateTimeOffset occurredAt,
        GeneratedEventDurability durability,
        GeneratedEventPayloadReference? payloadValue = null,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generatedEventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(generatorActivityExecutionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (branchId is not null && string.IsNullOrWhiteSpace(branchId))
            throw new ArgumentException("Branch ID cannot be blank when provided.", nameof(branchId));

        if (sequence < 0)
            throw new ArgumentOutOfRangeException(nameof(sequence), "Generated event sequence cannot be negative.");

        GeneratedEventId = generatedEventId;
        WorkflowExecutionId = workflowExecutionId;
        GeneratorActivityExecutionId = generatorActivityExecutionId;
        BranchId = branchId;
        Name = name;
        Sequence = sequence;
        OccurredAt = occurredAt;
        Durability = durability;
        PayloadValue = payloadValue;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
    }

    public string GeneratedEventId { get; }
    public string WorkflowExecutionId { get; }
    public string GeneratorActivityExecutionId { get; }
    public string? BranchId { get; }
    public string Name { get; }
    public long Sequence { get; }
    public DateTimeOffset OccurredAt { get; }
    public GeneratedEventDurability Durability { get; }
    public GeneratedEventPayloadReference? PayloadValue { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
}

/// <summary>Role-owned reference to the persisted payload of one generated event.</summary>
public sealed record GeneratedEventPayloadReference
{
    public GeneratedEventPayloadReference(string valueId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueId);
        ValueId = valueId;
    }

    public string ValueId { get; }
}

public enum GeneratedEventDurability
{
    Volatile,
    Durable,
    PolicyControlled
}
