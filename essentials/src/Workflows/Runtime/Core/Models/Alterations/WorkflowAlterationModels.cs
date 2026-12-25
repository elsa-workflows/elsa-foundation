using System.Collections.ObjectModel;
using System.Text.Json;

namespace Elsa.Workflows.Runtime.Core.Models.Alterations;

/// <summary>Frozen, authorization-scoped workflow execution filter for target capture.</summary>
public sealed record WorkflowAlterationQuerySelector
{
    public WorkflowAlterationQuerySelector(
        string? definitionId = null,
        WorkflowExecutionStatus? status = null,
        WorkflowRunKind? runKind = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? correlationId = null,
        string? workflowExecutionId = null,
        string? artifactId = null,
        bool matchAllAuthorized = false)
    {
        if (from is not null && to is not null && from > to)
            throw new ArgumentException("The query start timestamp cannot be after its end timestamp.");
        if (status is { } specifiedStatus && !Enum.IsDefined(specifiedStatus))
            throw new ArgumentOutOfRangeException(nameof(status));
        if (runKind is { } specifiedRunKind && !Enum.IsDefined(specifiedRunKind))
            throw new ArgumentOutOfRangeException(nameof(runKind));
        if (!matchAllAuthorized && string.IsNullOrWhiteSpace(definitionId) && status is null && runKind is null && from is null && to is null && string.IsNullOrWhiteSpace(correlationId) && string.IsNullOrWhiteSpace(workflowExecutionId) && string.IsNullOrWhiteSpace(artifactId))
            throw new ArgumentException("An otherwise empty execution query requires matchAllAuthorized.");

        DefinitionId = NormalizeOptional(definitionId);
        Status = status;
        RunKind = runKind;
        From = from;
        To = to;
        CorrelationId = NormalizeOptional(correlationId);
        WorkflowExecutionId = NormalizeOptional(workflowExecutionId);
        ArtifactId = NormalizeOptional(artifactId);
        MatchAllAuthorized = matchAllAuthorized;
    }

    public string? DefinitionId { get; }
    public WorkflowExecutionStatus? Status { get; }
    public WorkflowRunKind? RunKind { get; }
    public DateTimeOffset? From { get; }
    public DateTimeOffset? To { get; }
    public string? CorrelationId { get; }
    public string? WorkflowExecutionId { get; }
    public string? ArtifactId { get; }
    public bool MatchAllAuthorized { get; }

    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public enum WorkflowAlterationJobStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Cancelled
}

public enum WorkflowAlterationOutcomeStatus
{
    Succeeded,
    Failed,
    Skipped
}

/// <summary>Bounded, client-safe diagnostic evidence.</summary>
public sealed record WorkflowAlterationSafeFailure
{
    public WorkflowAlterationSafeFailure(string code, string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (message?.Length > 512)
            throw new ArgumentOutOfRangeException(nameof(message), "A safe alteration failure message is limited to 512 characters.");
        Code = code;
        Message = message;
    }

    public string Code { get; }
    public string? Message { get; }
}

/// <summary>Safe, ordered outcome for one submitted alteration envelope.</summary>
public sealed record WorkflowAlterationOutcome
{
    public WorkflowAlterationOutcome(int ordinal, string kind, int schemaVersion, WorkflowAlterationOutcomeStatus status, string code, string? message, DateTimeOffset recordedAt, IReadOnlyDictionary<string, string>? structuralMetadata = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentOutOfRangeException.ThrowIfLessThan(schemaVersion, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (message?.Length > 512)
            throw new ArgumentOutOfRangeException(nameof(message));
        var metadata = WorkflowAlterationModelSnapshots.Snapshot(structuralMetadata);
        if (metadata.Keys.Any(key => key.Contains("payload", StringComparison.OrdinalIgnoreCase) || key.Contains("value", StringComparison.OrdinalIgnoreCase) || key.Contains("exception", StringComparison.OrdinalIgnoreCase) || key.Contains("stack", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Alteration outcome metadata must contain structural identifiers only.", nameof(structuralMetadata));

        Ordinal = ordinal;
        Kind = kind;
        SchemaVersion = schemaVersion;
        Status = status;
        Code = code;
        Message = message;
        RecordedAt = recordedAt;
        StructuralMetadata = metadata;
    }

    public int Ordinal { get; }
    public string Kind { get; }
    public int SchemaVersion { get; }
    public WorkflowAlterationOutcomeStatus Status { get; }
    public string Code { get; }
    public string? Message { get; }
    public DateTimeOffset RecordedAt { get; }
    public IReadOnlyDictionary<string, string> StructuralMetadata { get; }

    /// <summary>
    /// The variable writes this alteration applied (spec 1221 FR-024): a <c>ModifyVariable</c> leaves one record with
    /// an <c>Alteration</c> writer, its versions and its commit sequence. Records hold no values, so the outcome stays
    /// structural. Absent for every other alteration.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<VariableWriteRecord>? VariableWrites { get; init; }
}

internal static class WorkflowAlterationModelSnapshots
{
    public static IReadOnlyDictionary<string, string> Snapshot(IReadOnlyDictionary<string, string>? values)
    {
        var snapshot = values?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        if (snapshot.Keys.Any(string.IsNullOrWhiteSpace) || snapshot.Values.Any(value => value is null))
            throw new ArgumentException("Metadata cannot contain blank keys or null values.", nameof(values));
        return new ReadOnlyDictionary<string, string>(snapshot);
    }
}
