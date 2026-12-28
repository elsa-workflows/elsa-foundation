namespace Elsa.Workflows.Runtime.Api.Requests;

internal sealed record GetActivityExecution(string WorkflowExecutionId, string ActivityExecutionId);
