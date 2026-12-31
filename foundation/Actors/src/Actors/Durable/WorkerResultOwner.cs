using Elsa.Actors.Ownership;

namespace Elsa.Actors.Durable;

/// <summary>Queues job results for one worker. Only the worker supplies the fence at commit time.</summary>
internal sealed class WorkerResultOwner(Worker worker)
{
    private readonly Worker _worker = worker;

    internal TimeSpan Lease => _worker.Lease;

    internal Task<WorkerResultDisposition> QueueQualifiedWorkerResultAsync(WorkerJobIdentity job, FoundationSelfIssuer? issuer,
        Func<PartitionFence, CancellationToken, Task<QualifiedWorkerResult>> commit, CancellationToken cancellationToken, out bool queued) =>
        _worker.QueueQualifiedWorkerResultAsync(job, issuer, commit, cancellationToken, out queued);

    internal Task<bool> HandInResultAsync(WorkerJobGrant grant, JobFinished outcome, FoundationSelfIssuer? issuer,
        Func<PartitionFence, CancellationToken, Task<QualifiedWorkerResult>> save, out bool queued) =>
        _worker.HandInResultAsync(grant, outcome, issuer, save, out queued);

    internal void CloseQualifiedWorkerResults(bool killed) => _worker.CloseQualifiedWorkerResults(killed);
}
