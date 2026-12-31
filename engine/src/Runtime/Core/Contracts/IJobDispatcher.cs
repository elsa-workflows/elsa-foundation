using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Hands the background jobs of workflows to another scheduler. Without one, every host runs them itself. A host has at most one.
/// </summary>
/// <remarks>
/// The scheduler's worker passes <see cref="JobDelivery.Reference"/> to <see cref="IJobRunner"/> on any host that has the job's code.
/// Elsa decides about retries, limits, cancellation and the result, so the scheduler does not need the job's arguments or its outcome.
/// </remarks>
public interface IJobDispatcher
{
    /// <summary>
    /// Returns when the scheduler has the job, without waiting for the job to run. Elsa offers the job again, under a new reference, when
    /// this fails or takes more than 30 seconds, and when no host started the job within five minutes.
    /// </summary>
    ValueTask DispatchAsync(JobDelivery delivery, CancellationToken cancellationToken);
}
