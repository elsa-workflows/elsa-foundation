using Elsa.Workflows.Runtime.Core.Incidents;

namespace Elsa.Workflows.Runtime.Api.Runs;

/// <summary>
/// An operator's retry: the number of the new attempt, the failed execution it repeats, and the operator's reason. The reason
/// is free text, so a caller who may not see values doesn't get it.
/// </summary>
internal sealed record ActivityExecutionRetryView(int Attempt, string ActivityExecutionId, string? Reason)
{
    public static ActivityExecutionRetryView? From(ActivityExecutionRetry? retry, bool canInspectSensitiveValues) =>
        retry is null ? null : new(retry.Attempt, retry.ActivityExecutionId, canInspectSensitiveValues ? retry.Reason : null);
}
