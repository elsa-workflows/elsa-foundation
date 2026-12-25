using Elsa.Tasks.Schedules;
using Elsa.Workflows.Runtime.Http.Contracts;
using Elsa.Workflows.Runtime.Http.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.Http.Tasks;

/// <summary>
/// Keeps this node's HTTP route table in line with standalone triggers that another node changed. The observer that
/// refreshes the table runs only on the node that made the change, so every node also runs this check.
/// </summary>
/// <remarks>
/// Only the shell stopping ends a check as cancellation. Any other <see cref="OperationCanceledException"/>, such as a
/// provider command timeout, is a failed check: it is logged and widens the interval.
/// </remarks>
public sealed class HttpEndpointRouteTableConvergencePumpTask(
    IHttpEndpointRouteTableSynchronizer synchronizer,
    IOptions<HttpEndpointRouteTableConvergenceOptions> options,
    ILogger<HttpEndpointRouteTableConvergencePumpTask> logger) : BackoffSweepWorkerTask(logger)
{
    protected override TimeSpan SweepInterval => options.Value.Interval;

    protected override TimeSpan MaxBackoffInterval => options.Value.MaxBackoffInterval;

    protected override async Task SweepAsync(CancellationToken cancellationToken)
    {
        if (await synchronizer.ConvergeAsync(cancellationToken))
            Logger.LogDebug("HTTP route table refreshed: the reserved routes changed since the last refresh");
    }

    protected override void OnSweepFailed(Exception exception, int consecutiveFailures, TimeSpan backoffInterval) =>
        Logger.LogError(
            exception,
            "HTTP route-table convergence check failed ({ConsecutiveFailures} consecutive); endpoints changed on other nodes are not served here until a check succeeds; backing off to {Interval}",
            consecutiveFailures,
            backoffInterval);

    protected override bool IsHandledSweepException(Exception exception) =>
        exception is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    protected override bool ShouldRethrowCancellation(OperationCanceledException exception, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested;
}
