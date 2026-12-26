using System.Diagnostics;
using Elsa.Workflows.Engine.Actors;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    // The internal owner supplies its current fence. The worker's grant is independent of that fence.
    // Result recording, releasing the origin slot and remembering the acknowledgement are one commit.
    internal Task<WorkerResultDisposition> QueueWorkerJobResultAsync(Worker owner, WorkerJobGrant grant, JobFinished outcome,
        TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token) =>
        QueueWorkerJobResultAsync(owner, grant, outcome, ownerLease, receiptRetention, token, out _);

    internal Task<WorkerResultDisposition> QueueWorkerJobResultAsync(Worker owner, WorkerJobGrant grant, JobFinished outcome,
        TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token, out bool queued, Watchdog? watchdog = null)
    {
        return owner.QueueQualifiedWorkerResultAsync(grant.Job.Partition, RootSelfIssuer, CommitAsync, token, out queued);

        Task<QualifiedWorkerResult> CommitAsync(PartitionFence fence, CancellationToken ct) => watchdog is null
            ? CommitQualifiedWorkerJobResultAsync(grant, outcome, fence, ownerLease, receiptRetention, ct)
            : watchdog.RunAsync("qualified worker result", ct, watched => new ValueTask<QualifiedWorkerResult>(
                CommitQualifiedWorkerJobResultAsync(grant, outcome, fence, ownerLease, receiptRetention, watched))).AsTask();
    }

    internal Task<WorkerResultDisposition> QueueStagedWorkerCompletionAsync(Worker owner, WorkerJobGrant grant,
        TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token, out bool queued, Watchdog watchdog) =>
        owner.QueueQualifiedWorkerResultAsync(grant.Job.Partition, RootSelfIssuer, (fence, ct) =>
            watchdog.RunAsync("qualified staged worker result", ct, watched => new ValueTask<QualifiedWorkerResult>(
                CommitQualifiedWorkerJobResultAsync(grant, null, fence, ownerLease, receiptRetention, watched))).AsTask(), token, out queued);

    internal async Task<QualifiedWorkerResult> CommitQualifiedWorkerJobResultAsync(WorkerJobGrant grant, JobFinished? outcome,
        PartitionFence fence, TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token)
    {
        RequireQualifiedRootWriter();
        if (fence.Partition != grant.Job.Partition || outcome is not null && !WorkerJobs.IsOutcomeOf(grant, outcome))
            return new(WorkerResultDisposition.Refused);
        var settlement = new WorkerResultCheckpoint(grant, outcome, receiptRetention);
        var committed = await CommitAsync(new CommitBatch(fence.Partition, fence.Epoch, fence.Position, ownerLease,
            false, [], [], []), settlement, Stopwatch.GetTimestamp(), token);
        if (!committed.Landed) return new(WorkerResultDisposition.Refused, FenceRefused: !settlement.Checked);
        var recorded = settlement.AcceptedPayload is { } accepted
            ? RootJobTicket.RecordedResult(grant.Job.Actor, grant.Job.Key, grant.Job.Generation, accepted) : null;
        return new(settlement.Disposition, committed, recorded, grant.Deadline);
    }

    private sealed record WorkerResultCheckpoint(WorkerJobGrant Grant, JobFinished? Submitted, TimeSpan ReceiptRetention) : QualifiedRootCheckpoint(0)
    {
        internal WorkerResultDisposition Disposition { get; private set; }
        internal bool Checked { get; private set; }
        internal string? AcceptedPayload { get; private set; }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            Checked = true;
            await using var engine = EngineDialect.For(db).Open(db);
            var jobs = new EfWorkerAssignmentTransaction(db, engine);
            (Disposition, AcceptedPayload) = await WorkerJobs.SettleAsync(jobs, Grant, Submitted, ReceiptRetention, token);
            return Disposition != WorkerResultDisposition.Refused;
        }
    }
}
