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

    internal Task<WorkerResultDisposition> QueueStagedWorkerCompletionAsync(Worker owner, WorkerJobGrant grant,
        TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token, out bool queued, Watchdog watchdog) =>
        owner.QueueQualifiedWorkerResultAsync(grant.Job.Partition, RootSelfIssuer, (fence, ct) =>
            watchdog.RunAsync("qualified staged worker result", ct, watched => new ValueTask<QualifiedWorkerResult>(
                CommitQualifiedWorkerJobResultAsync(grant, null, fence, ownerLease, receiptRetention, watched))).AsTask(), token, out queued);

    private async Task<QualifiedWorkerResult> CommitQualifiedWorkerJobResultAsync(WorkerJobGrant grant, JobFinished? outcome,
        PartitionFence fence, TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token)
    {
        RequireQualifiedRootWriter();
        if (fence.Partition != grant.Job.Partition || outcome is not null && !MatchesWorkerOutcome(grant, outcome))
            return new(WorkerResultDisposition.Refused);
        var receiptMs = checked((long)receiptRetention.TotalMilliseconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(receiptMs, nameof(receiptRetention));
        var payload = outcome is null ? null : JobResultEncoding.Payload(outcome);
        var settlement = new WorkerResultCheckpoint(grant, payload, payload is null ? null : WorkerOutcomeDigest(payload), receiptMs,
            ReportedDeadline: outcome?.Error == JobResultEncoding.DeadlineError);
        var committed = await CommitAsync(new CommitBatch(fence.Partition, fence.Epoch, fence.Position, ownerLease,
            false, [], [], []), settlement, Stopwatch.GetTimestamp(), token);
        if (!committed.Landed) return new(WorkerResultDisposition.Refused, FenceRefused: !settlement.Checked);
        var recorded = settlement.AcceptedPayload is { } accepted
            ? RootJobTicket.RecordedResult(grant.Job.Actor, grant.Job.Key, grant.Job.Generation, accepted) : null;
        return new(settlement.Disposition, committed, recorded, grant.Deadline);
    }

    private sealed record WorkerResultCheckpoint(WorkerJobGrant Grant, string? SubmittedPayload, byte[]? SubmittedDigest, long ReceiptMs,
        bool ReportedDeadline)
        : QualifiedRootCheckpoint(0)
    {
        internal WorkerResultDisposition Disposition { get; private set; }
        internal bool Checked { get; private set; }
        internal string? AcceptedPayload { get; private set; }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            Checked = true;
            if (!db.UsesRootWorkerAssignments) throw new StoreFormatException("Worker results require the qualification profile.");
            if (db.Database.IsNpgsql()) await RequirePostgresAssignmentSlotIndexAsync(db, token);
            var job = Grant.Job;
            var key = DurableKeyJson.Write(job.Key);
            var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
            var receipt = await ReadWorkerResultReceiptAsync(db, job, token);
            if (receipt is not null)
            {
                if (!MatchesWorkerReceipt(receipt, Grant, now, SubmittedDigest)) return false;
                Disposition = WorkerResultDisposition.AlreadyAccepted;
                AcceptedPayload = SubmittedPayload;
                return true;
            }

            // An exact acknowledgement can replay an already committed result. Only the deadline writer
            // can record a new timeout, so a report cannot introduce the reserved value.
            if (ReportedDeadline) return false;
            var row = await LockWorkerJobAsync(db, job, token, allowParked: true);
            if (!MatchesWorkerGrant(row, Grant) || row!.EnteredAt is null || SubmittedPayload is null && !row.HasPendingCompletion)
                return false;
            var inputs = row.ParkProof is null ? await LockOpenWorkerJobInputsAsync(db, job, row.Deadline, token) : null;
            var parked = row.ParkProof is null ? null : await LockParkedWorkerJobInputsAsync(db, job, row, token);
            if (inputs is null && parked is null) return false;
            now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
            if (!WorkerJobGrant.MaySettle(now, row.Deadline, row.LeaseUntil,
                    SubmittedPayload is null && row.HasPendingCompletion)) return false;
            var pending = row.HasPendingCompletion ? await ReadStagedCompletionPayloadAsync(db, job, token) : null;
            var payload = SubmittedPayload ?? pending;
            if (payload is null || pending is not null && pending != payload) return false;
            // Staging uses the canonical encoder. Compare the small reserved envelope without decoding a success.
            if (SubmittedPayload is null && payload == JobResultEncoding.Payload(new(job.Key, null, JobResultEncoding.DeadlineError)))
                return false;
            var digest = SubmittedDigest ?? WorkerOutcomeDigest(payload);
            var result = EncodeRootTimedJob(RootJobTicket.RecordedResult(job.Actor, job.Key, job.Generation, payload), job.Generation);
            if (parked is not null)
            {
                if (!FoundationMetadataLimits.FitsContent(payload) ||
                    !await ExchangeProtectedParkedResultAsync(db, job.Partition, job.Actor, parked, result, token)) return false;
            }
            else if (!await DeleteRootTimedRowsAsync(db, new(job.Actor, job.Creation), inputs!.Ids, token) ||
                await InsertRecordedTimedResultAsync(db, job.Partition, job.Actor, result, token) != 1)
                return false;

            var until = checked(now + ReceiptMs);
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "FoundationWorkerAssignments" SET "Slot" = NULL, "LeaseUntil" = NULL, "PendingResult" = NULL, "ReceiptUntil" = {until}, "ReceiptResult" = {digest}
                WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                    AND "Generation" = {job.Generation} AND "Attempt" = {Grant.Attempt} AND "ReceiptUntil" IS NULL
                """, token) != 1) return false;
            Disposition = WorkerResultDisposition.Accepted;
            AcceptedPayload = payload;
            return true;
        }
    }

    private static bool MatchesWorkerOutcome(WorkerJobGrant grant, JobFinished outcome) =>
        outcome.Key == grant.Job.Key && (outcome.Result is null) != (outcome.Error is null);

    private static byte[] WorkerOutcomeDigest(string payload) => SHA256.HashData(Encoding.UTF8.GetBytes(payload));

    private static bool MatchesWorkerReceipt(WorkerResultReceipt receipt, WorkerJobGrant grant, long now, byte[]? digest) =>
        now < receipt.ReceiptUntil && receipt.Worker == grant.Worker && receipt.Attempt == grant.Attempt &&
        receipt.AttemptNumber == grant.AttemptNumber && receipt.Deadline == grant.Deadline &&
        grant.Origin == new WorkerJobOrigin(grant.Job.Tenant, receipt.OriginPartition, receipt.OriginActor, receipt.OriginCreation) &&
        (digest is null || receipt.ReceiptResult.AsSpan().SequenceEqual(digest));

    private static Task<WorkerResultReceipt?> ReadWorkerResultReceiptAsync(KernelDb db, WorkerJobIdentity job, CancellationToken token) =>
        db.Database.SqlQuery<WorkerResultReceipt>($"""
            SELECT "Worker", "Attempt", "AttemptNumber", "Deadline", "OriginPartition", "OriginActor", "OriginCreation", "ReceiptUntil", "ReceiptResult"
            FROM "FoundationWorkerAssignments"
            WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                AND "Generation" = {job.Generation} AND "JobKey" = {DurableKeyJson.Write(job.Key)} AND "ReceiptUntil" IS NOT NULL
            """).SingleOrDefaultAsync(token);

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

    private const string ReceiptDueIndex = "IX_FoundationWorkerAssignments_ReceiptDue";
    private const string ReceiptDueColumns = """("Tenant", "ReceiptUntil") WHERE "ReceiptUntil" IS NOT NULL""";

    private static async Task RequireReceiptDueIndexAsync(KernelDb db, CancellationToken token)
    {
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM pg_catalog.pg_index i JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid
                JOIN pg_catalog.pg_am am ON am.oid = c.relam
                WHERE i.indrelid = '"FoundationWorkerAssignments"'::regclass AND c.relname = {ReceiptDueIndex}
                    AND am.amname = 'btree' AND i.indisvalid AND NOT i.indisunique AND i.indnkeyatts = 2 AND i.indnatts = 2
                    AND i.indisready AND i.indislive AND i.indoption::text = '0 0'
                    AND i.indcollation[0] = pg_catalog.to_regcollation('pg_catalog."C"') AND i.indcollation[1] = 0
                    AND NOT EXISTS (
                        SELECT 1 FROM pg_catalog.generate_series(0,1) k(n)
                        LEFT JOIN pg_catalog.pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=i.indkey[k.n] AND NOT a.attisdropped
                        LEFT JOIN pg_catalog.pg_opclass o ON o.oid=i.indclass[k.n]
                        WHERE a.attname IS DISTINCT FROM (CASE WHEN k.n=0 THEN 'Tenant' ELSE 'ReceiptUntil' END)::name
                            OR a.attcollation IS DISTINCT FROM i.indcollation[k.n] OR o.opcdefault IS DISTINCT FROM true
                            OR o.opcnamespace IS DISTINCT FROM 'pg_catalog'::regnamespace
                            OR o.opcmethod IS DISTINCT FROM am.oid OR o.opcintype IS DISTINCT FROM a.atttypid)
                    AND pg_catalog.pg_get_expr(i.indpred, i.indrelid, true) = '"ReceiptUntil" IS NOT NULL'
            ) AS "Value"
            """).SingleAsync(token)) throw new StoreFormatException("The receipt expiry index differs from this build.");
    }

    async Task<int> IWorkerJobStore.SweepWorkerReceiptsAsync(string tenant, int limit, CancellationToken token)
    {
        if (limit is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(limit));
        await using var db = create();
        if (!db.UsesRootWorkerPickup) throw new StoreFormatException("Pickup required.");
        if (db.Database.IsSqlite() && !await ReadSqliteRootSnapshotAsync(db, now =>
            db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT 1 FROM "FoundationWorkerAssignments"
                WHERE "Tenant"={tenant} AND "ReceiptUntil"<={now}) AS "Value"
                """).SingleAsync(token),token)) return 0;
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        if (db.Database.IsNpgsql()) await RequireReceiptDueIndexAsync(db, token);
        var cutoff = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        // SQLite uses the expiry index to select the page and rowid seeks to delete its rows.
        var count = db.Database.IsSqlite()
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM "FoundationWorkerAssignments" NOT INDEXED WHERE "Tenant"={tenant} AND "ReceiptUntil"<={cutoff}
                AND rowid IN (SELECT rowid FROM "FoundationWorkerAssignments"
                WHERE "Tenant"={tenant} AND "ReceiptUntil"<={cutoff} ORDER BY "ReceiptUntil" LIMIT {limit})
                """,token)
            : await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH candidates AS MATERIALIZED (SELECT locator AS ctid FROM (SELECT ctid AS locator FROM "FoundationWorkerAssignments"
                WHERE "Tenant"={tenant} AND "ReceiptUntil"<={cutoff}
                ORDER BY "ReceiptUntil" LIMIT 64) bounded LIMIT {limit}),
                due AS MATERIALIZED (SELECT t.ctid FROM candidates c JOIN "FoundationWorkerAssignments" t ON t.ctid=c.ctid
                    FOR UPDATE OF t SKIP LOCKED)
                DELETE FROM "FoundationWorkerAssignments" a USING due
                WHERE a.ctid=due.ctid AND a."Tenant"={tenant} AND a."ReceiptUntil"<={cutoff}
                """,token);
        await tx.CommitAsync(token);
        return count;
    }
}
