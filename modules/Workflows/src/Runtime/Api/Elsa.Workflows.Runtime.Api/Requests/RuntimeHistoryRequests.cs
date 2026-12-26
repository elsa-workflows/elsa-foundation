namespace Elsa.Workflows.Runtime.Api.Requests;

internal sealed record GetRuntimeHistory(string WorkflowExecutionId, int Limit = 100, string? Cursor = null,
    string? ActivityExecutionId = null, bool IncludeDescendants = false, string? Name = null, string? Search = null);

internal sealed record GetRuntimeHistoryEvent(string WorkflowExecutionId, string HistoryEventId);
