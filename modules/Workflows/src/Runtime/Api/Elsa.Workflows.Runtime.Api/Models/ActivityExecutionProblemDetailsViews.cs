namespace Elsa.Workflows.Runtime.Api.Models;

/// <summary>RFC 7807 response used by Runtime-owned activity execution inspection endpoints.</summary>
internal sealed record ActivityExecutionProblemDetailsView(
    string Type,
    string Title,
    int Status,
    string Detail,
    string Instance,
    string ErrorCode,
    string TraceId,
    IReadOnlyList<ActivityExecutionProblemDiagnosticView> Diagnostics);

/// <summary>Safe diagnostic extension point. Inspection request failures currently return an empty list.</summary>
internal sealed record ActivityExecutionProblemDiagnosticView(string Code, string Message, string Severity);
