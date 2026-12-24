using Kernel.Durable;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private sealed record QueuedWorkerRow(string Actor, long Creation, long Generation, string JobKey, int AttemptNumber, long Deadline, long OccupiedSlots);
    private sealed record DispatchBirth(string Header, string? Executable, string Reference, string? Fault, long Deadline,
        string? Parent, string Fingerprint, string Creator, int OriginPartition, string OriginActor, long OriginCreation);
    private sealed record ActiveWorkerRow(string OriginActor, long OriginCreation, int Slot, int Partition, string Actor, long Creation,
        long Generation, string JobKey, string Worker, string Attempt, int AttemptNumber, long LeaseUntil, long Deadline, bool HasPendingCompletion);

    bool IWorkerJobStore.SupportsWorkerScopeHints => postgres;

    async ValueTask<int[]?> IWorkerJobStore.ReadSparseWorkerScopesAsync(string tenant, WorkerScan scan, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootWorkerPickup || !db.Database.IsNpgsql())
            throw new StoreFormatException("Worker scope hints require PostgreSQL's pickup qualification profile.");
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);

        // Bound raw index entries, including duplicates. Never deduplicate a tenant-sized result in SQL.
        // On overflow the caller falls back to the existing partition batches.
        var query = scan switch
        {
            WorkerScan.Queued => """SELECT "Partition" AS "Value" FROM "FoundationWorkerAssignments" WHERE "Tenant" = {0} AND "Slot" IS NULL AND "ReceiptUntil" IS NULL LIMIT {1} /* sparse-queued */""",
            // Every pending result holds a slot. Count even unreported grants against the raw limit,
            // so this lookup uses the tenant-first slot index rather than scanning other tenants' results.
            WorkerScan.Staged => """SELECT CASE WHEN "PendingResult" IS NOT NULL THEN "Partition" END AS "Value" FROM "FoundationWorkerAssignments" WHERE "Tenant" = {0} AND "Slot" IS NOT NULL ORDER BY "OriginPartition", "OriginActor", "OriginCreation", "Slot" LIMIT {1} /* sparse-staged */""",
            WorkerScan.Assigned => """SELECT "OriginPartition" AS "Value" FROM "FoundationWorkerAssignments" WHERE "Tenant" = {0} AND "Slot" IS NOT NULL LIMIT {1} /* sparse-assigned */""",
            _ => throw new ArgumentOutOfRangeException(nameof(scan))
        };
        var scopes = await db.Database.SqlQueryRaw<int?>(query, tenant, JobWorkers.ScopeBatchSize + 1).ToArrayAsync(token);
        return scopes.Length <= JobWorkers.ScopeBatchSize ? scopes.Where(x => x.HasValue).Select(x => x.GetValueOrDefault()).ToArray() : null;
    }

    async Task<int[]> IWorkerJobStore.ReadWorkerScopesAsync(string tenant, int[] scopes, WorkerScan scan, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(scopes.Length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scopes.Length, JobWorkers.ScopeBatchSize);

        await using var db = create();
        if (!db.UsesRootWorkerPickup || !db.Database.IsNpgsql())
            throw new StoreFormatException("Worker scope hints require PostgreSQL's pickup qualification profile.");
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);

        var predicate = scan switch
        {
            WorkerScan.Queued => """a."Partition" = s.id AND a."Slot" IS NULL AND a."ReceiptUntil" IS NULL /* worker-scope-queued */""",
            WorkerScan.Staged => """a."Partition" = s.id AND a."PendingResult" IS NOT NULL /* worker-scope-staged */""",
            WorkerScan.Assigned => """a."OriginPartition" = s.id AND a."Slot" IS NOT NULL /* worker-scope-assigned */""",
            _ => throw new ArgumentOutOfRangeException(nameof(scan))
        };
        var query = $$"""
            SELECT s.id AS "Value" FROM unnest({0}::integer[]) AS s(id)
            CROSS JOIN LATERAL (
                SELECT 1 FROM "FoundationWorkerAssignments" a
                WHERE a."Tenant" = {1} AND {{predicate}} LIMIT 1
            ) present
            """;
        return await db.Database.SqlQueryRaw<int>(query, scopes, tenant).ToArrayAsync(token);
    }

    async Task<WorkerJobCount> IWorkerJobStore.CountWorkerJobsAsync(string tenant, int limit, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootWorkerPickup) throw new StoreFormatException("Worker pickup requires the pickup qualification profile.");
        if (db.Database.IsSqlite()) return await ReadSqliteRootSnapshotAsync(db, _ => CountAsync(), token);
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        return await CountAsync();

        Task<WorkerJobCount> CountAsync() => db.Database.SqlQuery<WorkerJobCount>($"""
            SELECT CAST((SELECT count(*) FROM (SELECT 1 FROM "FoundationWorkerAssignments"
                    WHERE "Tenant" = {tenant} AND "Slot" IS NULL AND "ReceiptUntil" IS NULL LIMIT {limit}) w) AS integer) AS "Waiting",
                CAST((SELECT count(*) FROM (SELECT 1 FROM "FoundationWorkerAssignments"
                    WHERE "Tenant" = {tenant} AND "Slot" IS NOT NULL LIMIT {limit}) r) AS integer) AS "Running"
            """).SingleAsync(token);
    }

    // This is a discovery read. The grant still verifies the exact job, prior attempt, deadline and origin capacity.
    async Task<QueuedWorkerJobPage> IWorkerJobStore.ReadQueuedWorkerJobsAsync(string tenant, int partition,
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
        return await ReadPageAsync(await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token));

        async Task<QueuedWorkerJobPage> ReadPageAsync(long now)
        {
            var rows = await db.Database.SqlQuery<QueuedWorkerRow>($"""
                SELECT "Actor", "Creation", "Generation", "JobKey", "AttemptNumber", "Deadline",
                    (SELECT COUNT(*) FROM "FoundationWorkerAssignments" active
                        WHERE active."Slot" IS NOT NULL AND active."Tenant" = q."Tenant"
                            AND active."OriginPartition" = q."OriginPartition" AND active."OriginActor" = q."OriginActor"
                            AND active."OriginCreation" = q."OriginCreation") AS "OccupiedSlots"
                FROM "FoundationWorkerAssignments" q
                WHERE "Tenant" = {tenant} AND "Partition" = {partition}
                    AND "Slot" IS NULL AND "ReceiptUntil" IS NULL
                    AND ("Actor", "Creation", "Generation") > ({after?.Actor ?? ""}, {after?.Creation ?? 0}, {after?.Generation ?? 0})
                ORDER BY "Actor", "Creation", "Generation" LIMIT {limit}
                """).ToArrayAsync(token);
            return new(rows.Where(row => row.Deadline > now && row.AttemptNumber < int.MaxValue)
                .Select(row => new QueuedWorkerJob(Identity(row), row.AttemptNumber, row.OccupiedSlots)).ToArray(),
                rows.Length == limit ? Identity(rows[^1]) : null);
        }

        WorkerJobIdentity Identity(QueuedWorkerRow row) =>
            new(tenant, partition, row.Actor, row.Creation, DurableKeyJson.Read<string>(row.JobKey), row.Generation);
    }

    async Task<QueuedWorkerDispatch?> IWorkerJobStore.ReadQueuedWorkerDispatchAsync(QueuedWorkerJob candidate, string? scheduleType, CancellationToken token)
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
            var birth = await db.Database.SqlQuery<DispatchBirth>($"""
                SELECT i."FoundationHeader" AS "Header", b."Executable", b."Reference", i."Fault", a."Deadline",
                    i."Parent", b."Fingerprint", b."Creator", a."OriginPartition", a."OriginActor", a."OriginCreation"
                FROM "FoundationWorkerAssignments" a JOIN "FoundationRootBirths" b ON b."Tenant" = a."Tenant"
                    AND b."Partition" = a."Partition" AND b."Actor" = a."Actor" AND b."Creation" = a."Creation"
                JOIN "Instances" i ON i."Id" = {job.Actor} AND i."Partition" = a."Partition"
                    AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
                WHERE a."Tenant" = {job.Tenant} AND a."Partition" = {job.Partition} AND a."Actor" = {job.Actor}
                    AND a."Creation" = {job.Creation} AND a."Generation" = {job.Generation}
                    AND a."JobKey" = {DurableKeyJson.Write(job.Key)} AND a."AttemptNumber" = {candidate.PriorAttempt}
                    AND a."Slot" IS NULL AND a."ReceiptUntil" IS NULL AND a."Deadline" > {now}
                    AND i."FoundationHeader" IS NOT NULL AND NOT i."Retired" AND NOT i."Suspended"
                    AND i."Status" = {(int)InstanceStatus.Running} AND i."FoundationParkAt" IS NULL
                """).SingleOrDefaultAsync(token);
            if (birth is null) return null;
            var header = DurableKeyJson.Read<RootHeader>(birth.Header);
            // A workflow created this actor from its own checkpoint. Its birth, and its parent while attached, must still be the same at entry.
            var generatedBirth = birth.Executable is null && birth.Creator == "root:" + job.Actor &&
                new InstanceRef(job.Actor).ChildAddress && CreationProtocol.IsPhysicalAddress(job.Actor);
            WorkerGeneratedChild? generated = null;
            WorkerJobOrigin? origin = null;
            if (birth.OriginActor != job.Actor || birth.OriginCreation != job.Creation || birth.OriginPartition != job.Partition)
            {
                if (!generatedBirth || birth.Parent is not null || birth.OriginActor == job.Actor ||
                    birth.OriginPartition != new InstanceRef(birth.OriginActor).Partition || birth.OriginCreation <= 0)
                    return null;
                origin = new(job.Tenant, birth.OriginPartition, birth.OriginActor, birth.OriginCreation);
            }
            else if (birth.Parent is { } parent)
            {
                if (!generatedBirth || await ReadAttachedWorkerParentAsync(db, job, parent, locked: false, token) is not { } exactParent)
                    return null;
                generated = new(birth.Fingerprint, exactParent);
            }
            else if (generatedBirth) generated = new(birth.Fingerprint, null);

            var id = StoredJobId(InboxKey.Ticket(job.Actor, job.Key, job.Creation, job.Generation));
            var stored = await db.Messages.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.InboxScope == RootTimedJobScope &&
                row.Partition == job.Partition && row.Target == job.Actor && row.JobGeneration == job.Generation && !row.Done, token);
            if (stored is null) return null;
            var message = DecodeRootTimedRow(stored);
            if (RootJobTicket.Read(message, job.Actor, header.Model, timed: true) is not { } ticket ||
                ticket.Key != job.Key || ticket.Deadline != birth.Deadline) return null;
            var state = header.Model != scheduleType ? null : await db.Database.SqlQuery<byte[]>(
                $"""SELECT "FoundationStateWire" AS "Value" FROM "Instances" WHERE "Id" = {job.Actor} AND "FoundationStateWire" IS NOT NULL""").SingleOrDefaultAsync(token);
            return new(candidate, header.Model, ticket.Arguments, message.Payload!,
                new(birth.Reference, header.Model, header.TypeData, header.Labels, birth.Parent, birth.Fault, generated), birth.Deadline,
                state is null ? null : RootSelfContent.Decode(state), origin);
        }
    }

    internal Task<WorkerJobGrant?> TryGrantDispatchedWorkerJobAsync(QueuedWorkerDispatch dispatch, string worker,
        int limit, TimeSpan lease, CancellationToken token) =>
        GrantWorkerJobAsync(dispatch.Queued.Job, worker, limit, lease, dispatch.Queued.PriorAttempt, token, dispatch.TicketPayload,
            dispatch.Binding.Generated is null ? null : dispatch.Binding, dispatch.DetachedOrigin);

    // Page over active origin slots. Receipts never occur in this index, and a live-only page still advances.
    async Task<ExpiredWorkerGrantPage> IWorkerJobStore.ReadExpiredWorkerGrantsAsync(string tenant, int originPartition,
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
                    "Worker", "Attempt", "AttemptNumber", "LeaseUntil", "Deadline", "PendingResult" IS NOT NULL AS "HasPendingCompletion"
                FROM "FoundationWorkerAssignments"
                WHERE "Tenant" = {tenant} AND "OriginPartition" = {originPartition} AND "Slot" IS NOT NULL
                    AND ("OriginActor", "OriginCreation", "Slot") > ({after?.Origin ?? ""}, {after?.Creation ?? 0}, {after?.Slot ?? 0})
                ORDER BY "OriginActor", "OriginCreation", "Slot" LIMIT {limit}
                """).ToArrayAsync(token);
            var grants = rows.Where(row => WorkerJobGrant.MayRelease(now, row.Deadline, row.LeaseUntil, row.HasPendingCompletion))
                .Select(row => new WorkerJobGrant(
                    new(tenant, row.Partition, row.Actor, row.Creation, DurableKeyJson.Read<string>(row.JobKey), row.Generation),
                    new(tenant, originPartition, row.OriginActor, row.OriginCreation),
                    row.Worker, row.Attempt, row.Slot, row.AttemptNumber, row.LeaseUntil, row.Deadline)).ToArray();
            return new(grants, rows.Length == limit ? new(rows[^1].OriginActor, rows[^1].OriginCreation, rows[^1].Slot) : null);
        }
    }
}
