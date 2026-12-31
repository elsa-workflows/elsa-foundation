using System.Diagnostics;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    // The internal owner supplies its current fence. The worker's grant is independent of that fence.
    // Result recording, releasing the origin slot and remembering the acknowledgement are one commit.
    internal Task<WorkerResultDisposition> QueueWorkerJobResultAsync(WorkerResultOwner owner, WorkerJobGrant grant, JobFinished outcome,
        TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token) =>
        QueueWorkerJobResultAsync(owner, grant, outcome, ownerLease, receiptRetention, token, out _);

    internal Task<WorkerResultDisposition> QueueWorkerJobResultAsync(WorkerResultOwner owner, WorkerJobGrant grant, JobFinished outcome,
        TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token, out bool queued, Watchdog? watchdog = null)
    {
        return owner.QueueQualifiedWorkerResultAsync(grant.Job, RootSelfIssuer, CommitAsync, token, out queued);

        Task<QualifiedWorkerResult> CommitAsync(PartitionFence fence, CancellationToken ct) => watchdog is null
            ? CommitQualifiedWorkerJobResultAsync(grant, outcome, fence, ownerLease, receiptRetention, ct)
            : watchdog.RunAsync("qualified worker result", ct, watched => new ValueTask<QualifiedWorkerResult>(
                CommitQualifiedWorkerJobResultAsync(grant, outcome, fence, ownerLease, receiptRetention, watched))).AsTask();
    }

    internal Task<WorkerResultDisposition> QueueStagedWorkerCompletionAsync(WorkerResultOwner owner, WorkerJobGrant grant,
        TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token, out bool queued, Watchdog watchdog) =>
        owner.QueueQualifiedWorkerResultAsync(grant.Job, RootSelfIssuer, (fence, ct) =>
            watchdog.RunAsync("qualified staged worker result", ct, watched => new ValueTask<QualifiedWorkerResult>(
                CommitQualifiedWorkerJobResultAsync(grant, null, fence, ownerLease, receiptRetention, watched))).AsTask(), token, out queued);

    internal Task<bool> HandInWorkerResultAsync(WorkerResultOwner owner, WorkerJobGrant grant, JobFinished outcome, TimeSpan receiptRetention,
        Watchdog watchdog, out bool queued) =>
        owner.HandInResultAsync(grant, outcome, RootSelfIssuer, (fence, ct) => watchdog.RunAsync("qualified worker result", ct, watched =>
            new ValueTask<QualifiedWorkerResult>(CommitQualifiedWorkerJobResultAsync(grant, outcome, fence, owner.Lease, receiptRetention, watched, taken: true))).AsTask(),
            out queued);

    /// <param name="taken">Whether a turn of the owner has taken this result from memory.</param>
    internal async Task<QualifiedWorkerResult> CommitQualifiedWorkerJobResultAsync(WorkerJobGrant grant, JobFinished? outcome,
        PartitionFence fence, TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token, bool taken = false)
    {
        if (fence.Partition != grant.Job.Partition || outcome is not null && !WorkerJobs.IsOutcomeOf(grant, outcome))
            return new(WorkerResultDisposition.Refused);
        var settlement = new WorkerResultCheckpoint(grant, outcome, taken, receiptRetention);
        var committed = await CommitAsync(new CommitBatch(fence.Partition, fence.Epoch, fence.Position, ownerLease,
            false, [], [], []), settlement, Stopwatch.GetTimestamp(), token);
        if (!committed.Landed) return new(WorkerResultDisposition.Refused, FenceRefused: !settlement.Checked);
        var recorded = settlement.AcceptedPayload is { } accepted
            ? RootJobTicket.RecordedResult(grant.Job.Actor, grant.Job.Key, grant.Job.Generation, accepted) : null;
        return new(settlement.Disposition, committed, recorded, grant.Deadline);
    }

    private sealed record WorkerResultCheckpoint(WorkerJobGrant Grant, JobFinished? Submitted, bool Taken, TimeSpan ReceiptRetention) : QualifiedRootCheckpoint(0)
    {
        internal WorkerResultDisposition Disposition { get; private set; }
        internal bool Checked { get; private set; }
        internal string? AcceptedPayload { get; private set; }

        internal override async Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token)
        {
            Checked = true;
            await using var engine = EngineDialect.For(db).Open(db);
            var jobs = new EfWorkerAssignmentTransaction(db, engine);
            (Disposition, AcceptedPayload) = await WorkerJobs.SettleAsync(jobs, Grant, Submitted, Taken, ReceiptRetention, token);
            return Disposition != WorkerResultDisposition.Refused;
        }
    }
}
