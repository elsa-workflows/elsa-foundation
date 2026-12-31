namespace Elsa.Workflows.Runtime.Core.Incidents;

/// <summary>An operator's retry of a failed activity.</summary>
/// <param name="Attempt">The number of the new attempt. The first retry is attempt 2.</param>
/// <param name="ActivityExecutionId">The failed execution that was retried.</param>
/// <param name="Reason">The operator's own words.</param>
internal sealed record ActivityExecutionRetry(int Attempt, string ActivityExecutionId, string Reason);
