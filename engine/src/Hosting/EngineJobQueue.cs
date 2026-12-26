using System.Collections.Concurrent;
using Elsa.Workflows.Engine.Durable;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>Reports a full or abandoned job queue, and pauses the workflows of this host that would add to a full one.</summary>
internal sealed class EngineJobQueue(ILogger<EngineJobQueue> logger)
{
    private readonly ConcurrentDictionary<string, JobQueueState> _pools = new(StringComparer.Ordinal);

    internal bool IsFull(string? pool) => _pools.TryGetValue(pool ?? JobPool.Default, out var queue) && queue.IsFull;

    internal void Changed(JobQueueState queue)
    {
        var before = _pools.GetValueOrDefault(queue.Pool);
        _pools[queue.Pool] = queue;
        if (queue.IsStuck && !before.IsStuck)
            logger.LogWarning("{Waiting} background jobs wait in worker pool {Pool}, and none has run for a minute. This host is not in that pool. " +
                "Check that a host with the pool in its JobPools setting runs and is not busy with the jobs of its other pools.", queue.Waiting, queue.Pool);
        if (!queue.IsStuck && before.IsStuck)
            logger.LogInformation("Worker pool {Pool} no longer stands still: {Waiting} background jobs wait and {Running} run.",
                queue.Pool, queue.Waiting, queue.Running);
        if (queue.IsFull && !before.IsFull)
            logger.LogWarning("The background job queue of worker pool {Pool} is full: {Waiting} jobs wait and {Running} run. " +
                "Workflows wait before they start another background activity there. Add hosts, or raise Jobs per host if the pool's hosts " +
                "have CPU and memory left.", queue.Pool, queue.Waiting, queue.Running);
        if (!queue.IsFull && before.IsFull)
            logger.LogInformation("The background job queue of worker pool {Pool} has room again: {Waiting} jobs wait and {Running} run.",
                queue.Pool, queue.Waiting, queue.Running);
    }
}
