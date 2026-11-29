using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Api.Requests;

public sealed record GetWorkflowInstance(
    string WorkflowExecutionId,
    int ActivityPageSize = RuntimeStorePageRequest.DefaultLimit,
    string? ActivityContinuationToken = null)
{
    /// <summary>Optionally wait up to 15 seconds for a settled status, then return the latest authorized view.</summary>
    public int WaitForCompletionSeconds { get; init; }
}
