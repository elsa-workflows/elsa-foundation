using Kernel.Durable;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>How many background jobs run at once in this host, and of one workflow over all hosts.</summary>
internal sealed record KernelJobLimits(int PerHost, int PerWorkflow);

/// <summary>Reports a full job queue, and pauses the workflows of this host while it is full.</summary>
internal sealed class KernelJobQueue(ILogger<KernelJobQueue> logger)
{
    private volatile bool _isFull;

    internal bool IsFull => _isFull;

    internal void Changed(JobQueueState queue)
    {
        _isFull = queue.IsFull;
        if (queue.IsFull)
            logger.LogWarning("The background job queue is full: {Waiting} jobs wait and {Running} run. " +
                "Workflows wait before they start another background activity. Add hosts, or raise Jobs per host if this host " +
                "has CPU and memory left.", queue.Waiting, queue.Running);
        else
            logger.LogInformation("The background job queue has room again: {Waiting} jobs wait and {Running} run.", queue.Waiting, queue.Running);
    }
}
