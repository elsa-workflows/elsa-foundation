using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Api.Requests;

/// <summary>The workflow instance read; <c>Format</c> is the optional <c>format</c> query value for the outputs (spec 1249, provisional: <c>snapshot</c> or <c>plain</c>).</summary>
internal sealed record GetWorkflowInstance(
    string WorkflowExecutionId,
    int ActivityPageSize = RuntimeStorePageRequest.DefaultLimit,
    string? ActivityContinuationToken = null,
    string? Format = null);
