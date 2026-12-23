using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // The internal owner supplies its current fence. The worker's grant is independent of that fence.
    // Result recording, releasing the origin slot and remembering the acknowledgement are one commit.
    internal async Task<WorkerResultDisposition> CommitWorkerJobResultAsync(WorkerJobGrant grant, JobFinished outcome,
        PartitionFence fence, TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token) =>
        (await CommitQualifiedWorkerJobResultAsync(grant, outcome, fence, ownerLease, receiptRetention, token)).Disposition;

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

    private async Task<QualifiedWorkerResult> CommitQualifiedWorkerJobResultAsync(WorkerJobGrant grant, JobFinished outcome,
        PartitionFence fence, TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token)
    {
        RequireQualifiedRootWriter();
        if (fence.Partition != grant.Job.Partition || outcome.Key != grant.Job.Key ||
            (outcome.Result is null) == (outcome.Error is null)) return new(WorkerResultDisposition.Refused);
        var receiptMs = checked((long)receiptRetention.TotalMilliseconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(receiptMs, nameof(receiptRetention));
        var payload = JobResultEncoding.Payload(outcome);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        var settlement = new WorkerResultCheckpoint(grant, payload, digest, receiptMs);
        var committed = await CommitAsync(new CommitBatch(fence.Partition, fence.Epoch, fence.Position, ownerLease,
            false, [], [], []), settlement, Stopwatch.GetTimestamp(), token);
        if (!committed.Landed) return new(WorkerResultDisposition.Refused, FenceRefused: !settlement.Checked);
        var recorded = RootJobTicket.RecordedResult(grant.Job.Actor, grant.Job.Key, grant.Job.Generation, payload);
        return new(settlement.Disposition, committed, recorded, grant.Deadline);
    }

    private sealed record WorkerResultCheckpoint(WorkerJobGrant Grant, string Payload, byte[] Digest, long ReceiptMs)
        : QualifiedRootCheckpoint(0)
    {
        internal WorkerResultDisposition Disposition { get; private set; }
        internal bool Checked { get; private set; }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            Checked = true;
            if (!db.UsesRootWorkerAssignments) throw new StoreFormatException("Worker results require the qualification profile.");
            if (db.Database.IsNpgsql()) await RequirePostgresAssignmentSlotIndexAsync(db, token);
            var job = Grant.Job;
            var key = DurableKeyJson.Write(job.Key);
            var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
            var receipt = await db.Database.SqlQuery<WorkerResultReceipt>($"""
                SELECT "Worker", "Attempt", "AttemptNumber", "Deadline", "OriginPartition", "OriginActor", "OriginCreation", "ReceiptUntil", "ReceiptResult"
                FROM "FoundationWorkerAssignments"
                WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                    AND "Generation" = {job.Generation} AND "JobKey" = {key} AND "ReceiptUntil" IS NOT NULL
                """).SingleOrDefaultAsync(token);
            if (receipt is not null)
            {
                if (now >= receipt.ReceiptUntil || receipt.Worker != Grant.Worker || receipt.Attempt != Grant.Attempt ||
                    receipt.AttemptNumber != Grant.AttemptNumber || receipt.Deadline != Grant.Deadline ||
                    Grant.Origin != new WorkerJobOrigin(job.Tenant, receipt.OriginPartition, receipt.OriginActor, receipt.OriginCreation) ||
                    !receipt.ReceiptResult.AsSpan().SequenceEqual(Digest)) return false;
                Disposition = WorkerResultDisposition.AlreadyAccepted;
                return true;
            }

            var row = await LockWorkerJobAsync(db, job, token, allowParked: true);
            if (!MatchesWorkerGrant(row, Grant) || row!.EnteredAt is null) return false;
            var inputs = row.ParkProof is null ? await LockOpenWorkerJobInputsAsync(db, job, row.Deadline, token) : null;
            var parked = row.ParkProof is null ? null : await LockParkedWorkerJobInputsAsync(db, job, row, token);
            if (inputs is null && parked is null) return false;
            now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
            if (now >= row.Deadline || now >= row.LeaseUntil) return false;
            var result = EncodeRootTimedJob(RootJobTicket.RecordedResult(job.Actor, job.Key, job.Generation, Payload), job.Generation);
            if (parked is not null)
            {
                if (!FoundationMetadataLimits.FitsContent(Payload) ||
                    !await ExchangeProtectedParkedResultAsync(db, job.Partition, job.Actor, parked, result, token)) return false;
            }
            else if (!await DeleteRootTimedRowsAsync(db, new(job.Actor, job.Creation), inputs!, token) ||
                await InsertRecordedTimedResultAsync(db, job.Partition, job.Actor, result, token) != 1)
                return false;

            var until = checked(now + ReceiptMs);
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "FoundationWorkerAssignments" SET "Slot" = NULL, "LeaseUntil" = NULL, "ReceiptUntil" = {until}, "ReceiptResult" = {Digest}
                WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                    AND "Generation" = {job.Generation} AND "Attempt" = {Grant.Attempt} AND "ReceiptUntil" IS NULL
                """, token) != 1) return false;
            Disposition = WorkerResultDisposition.Accepted;
            return true;
        }
    }

    private sealed record WorkerResultReceipt(string Worker, string Attempt, int AttemptNumber, long Deadline, int OriginPartition,
        string OriginActor, long OriginCreation, long ReceiptUntil, byte[] ReceiptResult);

    // One keyed deletion is bounded and cannot affect an unapplied inbox result. Choosing a sweep schedule is separate.
    internal async Task<bool> ForgetExpiredWorkerResultAsync(WorkerJobIdentity job, CancellationToken token)
    {
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        var key = DurableKeyJson.Write(job.Key);
        var removed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "FoundationWorkerAssignments"
            WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                AND "Generation" = {job.Generation} AND "JobKey" = {key} AND "ReceiptUntil" <= {now}
            """, token);
        if (removed != 1) return false;
        await tx.CommitAsync(token);
        return true;
    }
}
