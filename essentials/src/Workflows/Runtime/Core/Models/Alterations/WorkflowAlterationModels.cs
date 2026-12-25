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
