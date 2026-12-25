using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Runs the jobs that an <see cref="IJobDispatcher"/> gave to another scheduler.</summary>
public interface IJobRunner
{
    /// <summary>
    /// Runs a job on this host and returns when the attempt is over, whether it succeeded or failed. It does nothing for a reference
    /// that was used before or is out of date, so a scheduler may repeat its call. It fails, and the reference stays usable, when this
    /// host does not have the job's code or is not running.
    /// </summary>
    /// <param name="reference">The <see cref="JobDelivery.Reference"/>.</param>
    /// <param name="cancellationToken">Cancels the job's code. Elsa offers the job again once that code has returned.</param>
    Task RunAsync(string reference, CancellationToken cancellationToken);
}
