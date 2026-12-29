using Elsa.Actors.Ownership;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>Queues job results for one worker. Only the worker supplies the fence at commit time.</summary>
internal sealed class WorkerResultOwner(Worker worker)
{
    private readonly Worker _worker = worker;

    internal TimeSpan Lease => _worker.Lease;

    internal Task<WorkerResultDisposition> QueueQualifiedWorkerResultAsync(int partition, FoundationSelfIssuer? issuer,
        Func<PartitionFence, CancellationToken, Task<QualifiedWorkerResult>> commit, CancellationToken cancellationToken, out bool queued) =>
        _worker.QueueQualifiedWorkerResultAsync(partition, issuer, commit, cancellationToken, out queued);

    internal void CloseQualifiedWorkerResults(bool killed) => _worker.CloseQualifiedWorkerResults(killed);
}
