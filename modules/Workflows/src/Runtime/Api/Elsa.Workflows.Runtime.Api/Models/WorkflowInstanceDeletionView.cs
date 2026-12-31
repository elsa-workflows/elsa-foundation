namespace Elsa.Workflows.Runtime.Api.Models;

internal sealed record WorkflowInstanceDeletionView(string WorkflowExecutionId, string Status = "Deleted");
