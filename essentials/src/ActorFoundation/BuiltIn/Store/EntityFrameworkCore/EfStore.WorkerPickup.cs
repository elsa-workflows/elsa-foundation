using Kernel.Durable;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private const string WorkerPickupIndex = "IX_FoundationWorkerAssignments_Queued";
    private const string WorkerPickupIndexColumns = """
        ("Tenant", "Partition", "Actor", "Creation", "Generation") WHERE "Slot" IS NULL AND "ReceiptUntil" IS NULL
        """;

    internal sealed record QueuedWorkerJob(WorkerJobIdentity Job, int PriorAttempt);
    internal sealed record QueuedWorkerJobPage(QueuedWorkerJob[] Jobs, WorkerJobIdentity? Next);
    internal sealed record QueuedWorkerDispatch(QueuedWorkerJob Queued, string Model, string Executable,
        string? Arguments, string TicketPayload);
    internal sealed record ActiveWorkerCursor(string Origin, long Creation, int Slot);
    internal sealed record ExpiredWorkerGrantPage(WorkerJobGrant[] Grants, ActiveWorkerCursor? Next);
    private sealed record QueuedWorkerRow(string Actor, long Creation, long Generation, string JobKey, int AttemptNumber, long Deadline);
    private sealed record DispatchBirth(string Header, string Executable);
    private sealed record ActiveWorkerRow(string OriginActor, long OriginCreation, int Slot, int Partition, string Actor, long Creation,
        long Generation, string JobKey, string Worker, string Attempt, int AttemptNumber, long LeaseUntil, long Deadline);

    // This is a discovery read. The grant still verifies the exact job, prior attempt, deadline and origin capacity.
    internal async Task<QueuedWorkerJobPage> ReadQueuedWorkerJobsAsync(string tenant, int partition,
        WorkerJobIdentity? after, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 500);
        if (after is not null && (after.Tenant != tenant || after.Partition != partition))
            throw new ArgumentException("The pickup cursor must use the requested tenant and partition.", nameof(after));
        await using var db = create();
        if (!db.UsesRootWorkerPickup) throw new StoreFormatException("Worker pickup requires the pickup qualification profile.");
        if (db.Database.IsSqlite()) return await ReadSqliteRootSnapshotAsync(db, ReadPageAsync, token);
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        await RequirePostgresWorkerPickupIndexAsync(db, token);
        return await ReadPageAsync(await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token));

        async Task<QueuedWorkerJobPage> ReadPageAsync(long now)
        {
            var rows = await db.Database.SqlQuery<QueuedWorkerRow>($"""
                SELECT "Actor", "Creation", "Generation", "JobKey", "AttemptNumber", "Deadline"
                FROM "FoundationWorkerAssignments"
                WHERE "Tenant" = {tenant} AND "Partition" = {partition}
                    AND "Slot" IS NULL AND "ReceiptUntil" IS NULL
                    AND ("Actor", "Creation", "Generation") > ({after?.Actor ?? ""}, {after?.Creation ?? 0}, {after?.Generation ?? 0})
                ORDER BY "Actor", "Creation", "Generation" LIMIT {limit}
                """).ToArrayAsync(token);
            return new(rows.Where(row => row.Deadline > now && row.AttemptNumber < int.MaxValue)
                .Select(row => new QueuedWorkerJob(Identity(row), row.AttemptNumber)).ToArray(),
                rows.Length == limit ? Identity(rows[^1]) : null);
        }

        WorkerJobIdentity Identity(QueuedWorkerRow row) =>
            new(tenant, partition, row.Actor, row.Creation, DurableKeyJson.Read<string>(row.JobKey), row.Generation);
    }

    internal async Task<QueuedWorkerDispatch?> ReadQueuedWorkerDispatchAsync(QueuedWorkerJob candidate, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootWorkerPickup) throw new StoreFormatException("Worker pickup requires the pickup qualification profile.");
        if (db.Database.IsSqlite()) return await ReadSqliteRootSnapshotAsync(db, ReadDispatchAsync, token);
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        return await ReadDispatchAsync(await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token));

        async Task<QueuedWorkerDispatch?> ReadDispatchAsync(long now)
        {
            var job = candidate.Job;
            if (job.Creation != 1) return null;
            // This qualification routes published roots. A detached work carrier needs its own route.
            var birth = await db.Database.SqlQuery<DispatchBirth>($"""
                SELECT i."FoundationHeader" AS "Header", b."Executable"
                FROM "FoundationWorkerAssignments" a JOIN "FoundationRootBirths" b ON b."Tenant" = a."Tenant"
                    AND b."Partition" = a."Partition" AND b."Actor" = a."Actor" AND b."Creation" = a."Creation"
                JOIN "Instances" i ON i."Id" = {job.Actor} AND i."Partition" = a."Partition"
                    AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
                WHERE a."Tenant" = {job.Tenant} AND a."Partition" = {job.Partition} AND a."Actor" = {job.Actor}
                    AND a."Creation" = {job.Creation} AND a."Generation" = {job.Generation}
                    AND a."JobKey" = {DurableKeyJson.Write(job.Key)} AND a."AttemptNumber" = {candidate.PriorAttempt}
                    AND a."Slot" IS NULL AND a."ReceiptUntil" IS NULL AND a."Deadline" > {now}
                    AND a."OriginPartition" = a."Partition" AND a."OriginActor" = a."Actor" AND a."OriginCreation" = a."Creation"
                    AND b."Executable" IS NOT NULL AND i."FoundationHeader" IS NOT NULL
                    AND i."Parent" IS NULL AND NOT i."Retired" AND NOT i."Suspended"
                    AND i."Status" = {(int)InstanceStatus.Running} AND i."FoundationParkAt" IS NULL
                """).SingleOrDefaultAsync(token);
            if (birth is null) return null;

            var id = StoredJobId(InboxKey.Ticket(job.Actor, job.Key, job.Creation, job.Generation));
            var stored = await db.Messages.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.InboxScope == RootTimedJobScope &&
                row.Partition == job.Partition && row.Target == job.Actor && row.JobGeneration == job.Generation && !row.Done, token);
            if (stored is null) return null;
            var message = DecodeRootTimedRow(stored);
            var header = DurableKeyJson.Read<RootHeader>(birth.Header);
            return RootJobTicket.Read(message, job.Actor, header.Model, timed: true) is { } ticket
                ? new(candidate, header.Model, birth.Executable, ticket.Arguments, message.Payload!)
                : null;
        }
    }

    internal Task<WorkerJobGrant?> TryGrantDispatchedWorkerJobAsync(QueuedWorkerDispatch dispatch, string worker,
        int limit, TimeSpan lease, CancellationToken token) =>
        GrantWorkerJobAsync(dispatch.Queued.Job, worker, limit, lease, dispatch.Queued.PriorAttempt, token, dispatch.TicketPayload);

    // Page over active origin slots. Receipts never occur in this index, and a live-only page still advances.
    internal async Task<ExpiredWorkerGrantPage> ReadExpiredWorkerGrantsAsync(string tenant, int originPartition,
        ActiveWorkerCursor? after, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 500);
        await using var db = create();
        if (!db.UsesRootWorkerPickup) throw new StoreFormatException("Worker pickup requires the pickup qualification profile.");
        if (db.Database.IsSqlite()) return await ReadSqliteRootSnapshotAsync(db, ReadPageAsync, token);
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        return await ReadPageAsync(await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token));

        async Task<ExpiredWorkerGrantPage> ReadPageAsync(long now)
        {
            var rows = await db.Database.SqlQuery<ActiveWorkerRow>($"""
                SELECT "OriginActor", "OriginCreation", "Slot", "Partition", "Actor", "Creation", "Generation", "JobKey",
                    "Worker", "Attempt", "AttemptNumber", "LeaseUntil", "Deadline"
                FROM "FoundationWorkerAssignments"
                WHERE "Tenant" = {tenant} AND "OriginPartition" = {originPartition} AND "Slot" IS NOT NULL
                    AND ("OriginActor", "OriginCreation", "Slot") > ({after?.Origin ?? ""}, {after?.Creation ?? 0}, {after?.Slot ?? 0})
                ORDER BY "OriginActor", "OriginCreation", "Slot" LIMIT {limit}
                """).ToArrayAsync(token);
            var grants = rows.Where(row => row.LeaseUntil <= now && now < row.Deadline)
                .Select(row => new WorkerJobGrant(
                    new(tenant, row.Partition, row.Actor, row.Creation, DurableKeyJson.Read<string>(row.JobKey), row.Generation),
                    new(tenant, originPartition, row.OriginActor, row.OriginCreation),
                    row.Worker, row.Attempt, row.Slot, row.AttemptNumber, row.LeaseUntil, row.Deadline)).ToArray();
            return new(grants, rows.Length == limit ? new(rows[^1].OriginActor, rows[^1].OriginCreation, rows[^1].Slot) : null);
        }
    }

    private static async Task RequirePostgresWorkerPickupIndexAsync(KernelDb db, CancellationToken token)
    {
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM pg_catalog.pg_index i JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid
                JOIN pg_catalog.pg_am am ON am.oid = c.relam
                WHERE i.indrelid = '"FoundationWorkerAssignments"'::regclass AND c.relname = {WorkerPickupIndex}
                    AND am.amname = 'btree' AND i.indisvalid AND NOT i.indisunique AND i.indnkeyatts = 5 AND i.indnatts = 5
                    AND pg_catalog.pg_get_indexdef(i.indexrelid, 1, true) = '"Tenant"'
                    AND pg_catalog.pg_get_indexdef(i.indexrelid, 2, true) = '"Partition"'
                    AND pg_catalog.pg_get_indexdef(i.indexrelid, 3, true) = '"Actor"'
                    AND pg_catalog.pg_get_indexdef(i.indexrelid, 4, true) = '"Creation"'
                    AND pg_catalog.pg_get_indexdef(i.indexrelid, 5, true) = '"Generation"'
                    AND pg_catalog.pg_get_expr(i.indpred, i.indrelid, true) = '"Slot" IS NULL AND "ReceiptUntil" IS NULL'
            ) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The PostgreSQL worker pickup index differs from this build.");
    }
}
