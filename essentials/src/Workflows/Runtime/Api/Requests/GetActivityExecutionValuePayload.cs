namespace Elsa.Workflows.Runtime.Api.Requests;

/// <summary>The value-evidence payload read; <c>Format</c> is the optional <c>format</c> query value (spec 1249, provisional: <c>snapshot</c> or <c>plain</c>).</summary>
public sealed record GetActivityExecutionValuePayload(
    string WorkflowExecutionId,
    string ActivityExecutionId,
    string EvidenceId,
    string? Format = null);
