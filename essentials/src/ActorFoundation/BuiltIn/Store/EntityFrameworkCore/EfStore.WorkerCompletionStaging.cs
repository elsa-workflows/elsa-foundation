using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal enum StageWorkerCompletion { Refused, Staged, AlreadyStaged, AlreadyAccepted }

    // Staging is authorized by the exact worker grant. Only the serialized workflow owner can accept it.
    internal async Task<StageWorkerCompletion> StageWorkerCompletionAsync(WorkerJobGrant grant, JobFinished outcome, CancellationToken token)
    {
        if (!MatchesWorkerOutcome(grant, outcome)) return StageWorkerCompletion.Refused;
        var payload = JobResultEncoding.Payload(outcome);
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        var job = grant.Job;
        var assignment = await LockWorkerJobAsync(db, job, token);
        if (!MatchesWorkerGrant(assignment, grant) || assignment is not { EnteredAt: not null, LeaseUntil: { } lease })
        {
            var receipt = await ReadWorkerResultReceiptAsync(db, job, token);
            return receipt is not null && MatchesWorkerReceipt(receipt, grant,
                await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token), WorkerOutcomeDigest(payload))
                ? StageWorkerCompletion.AlreadyAccepted : StageWorkerCompletion.Refused;
        }

        if (await LockOpenWorkerJobInputsAsync(db, job, assignment.Deadline, token) is null)
            return StageWorkerCompletion.Refused;
        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        if (now >= lease || now >= assignment.Deadline) return StageWorkerCompletion.Refused;
        var key = DurableKeyJson.Write(job.Key);
        if (assignment.HasPendingCompletion)
        {
            return await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "FoundationWorkerAssignments"
                WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                    AND "Generation" = {job.Generation} AND "JobKey" = {key} AND "Attempt" = {grant.Attempt}
                    AND "PendingResult" = {payload}) AS "Value"
                """).SingleAsync(token) ? StageWorkerCompletion.AlreadyStaged : StageWorkerCompletion.Refused;
        }

        if (outcome.Error == JobResultEncoding.DeadlineError) return StageWorkerCompletion.Refused;
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "FoundationWorkerAssignments" SET "PendingResult" = {payload}
            WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                AND "Generation" = {job.Generation} AND "JobKey" = {key} AND "Attempt" = {grant.Attempt}
                AND "PendingResult" IS NULL AND "ReceiptUntil" IS NULL
            """, token) != 1) return StageWorkerCompletion.Refused;
        await tx.CommitAsync(token);
        return StageWorkerCompletion.Staged;
    }

    private static Task<string?> ReadStagedCompletionPayloadAsync(KernelDb db, WorkerJobIdentity job, CancellationToken token) =>
        db.Database.SqlQuery<string?>($"""
            SELECT "PendingResult" AS "Value" FROM "FoundationWorkerAssignments"
            WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                AND "Generation" = {job.Generation} AND "JobKey" = {DurableKeyJson.Write(job.Key)}
                AND "ReceiptUntil" IS NULL
            """).SingleOrDefaultAsync(token);

    internal sealed record StagedWorkerCompletionPage(WorkerJobGrant[] Grants, WorkerJobIdentity? Next);
    private sealed record StagedWorkerReference(string Actor, long Creation, long Generation, string JobKey,
        int OriginPartition, string OriginActor, long OriginCreation, string Worker, string Attempt, int Slot,
        int AttemptNumber, long LeaseUntil, long Deadline, bool Eligible);

    // Polling is scoped to an authorized tenant and an owned partition. The cursor is taken from the raw
    // indexed page so even an entirely suspended or expired page advances without reading any body.
    internal async Task<StagedWorkerCompletionPage> ReadStagedWorkerCompletionsAsync(string tenant, int partition,
        WorkerJobIdentity? after, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 500);
        if (after is not null && (after.Tenant != tenant || after.Partition != partition))
            throw new ArgumentException("The completion cursor must use the requested tenant and partition.", nameof(after));
        await using var db = create();
        if (db.Database.IsSqlite())
        {
            if (!db.UsesRootWorkerAssignments) throw new StoreFormatException("Worker assignments require the qualification profile.");
            return await ReadSqliteRootSnapshotAsync(db, ReadPageAsync, token);
        }
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        return await ReadPageAsync(now);

        async Task<StagedWorkerCompletionPage> ReadPageAsync(long now)
        {
            FormattableString query = $"""
                WITH page AS (
                    SELECT a."Actor", a."Creation", a."Generation", a."JobKey", a."OriginPartition", a."OriginActor", a."OriginCreation",
                        a."Worker", a."Attempt", a."Slot", a."AttemptNumber", a."LeaseUntil", a."Deadline", a."Tenant", a."Partition"
                    FROM "FoundationWorkerAssignments" a
                    WHERE a."Tenant" = {tenant} AND a."Partition" = {partition} AND a."PendingResult" IS NOT NULL
                        AND (a."Actor", a."Creation", a."Generation") > ({after?.Actor ?? ""}, {after?.Creation ?? 0}, {after?.Generation ?? 0})
                    ORDER BY a."Actor", a."Creation", a."Generation" LIMIT {limit}
                )
                SELECT a."Actor", a."Creation", a."Generation", a."JobKey", a."OriginPartition", a."OriginActor", a."OriginCreation",
                    a."Worker", a."Attempt", a."Slot", a."AttemptNumber", a."LeaseUntil", a."Deadline",
                    (i."Id" IS NOT NULL AND a."LeaseUntil" > {now} AND a."Deadline" > {now} AND NOT i."Retired" AND NOT i."Suspended"
                        AND ((i."Status" = {(int)InstanceStatus.Running} AND i."FoundationParkAt" IS NULL)
                            OR (i."Status" = {(int)InstanceStatus.Faulted} AND i."FoundationParkAt" IS NOT NULL
                                AND i."FoundationParkLiveJob" IS NOT NULL AND i."FoundationHeader" IS NOT NULL
                                AND i."FoundationParkClearing" IS NULL AND i."FoundationParkJobResult" IS NULL))) AS "Eligible"
                FROM page a LEFT JOIN "FoundationRootBirths" b ON b."Tenant" = a."Tenant"
                    AND b."Partition" = a."Partition" AND b."Actor" = a."Actor" AND b."Creation" = a."Creation"
                LEFT JOIN "Instances" i ON i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
                    AND i."Partition" = b."Partition" AND i."Id" = b."Actor"/*instance-collation*/
                ORDER BY a."Actor", a."Creation", a."Generation"
                """;
            // PostgreSQL's instance ID primary key uses the database's deterministic default collation.
            // Match it for this equality alone. The pending page retains the assignment key's ordinal order.
            query = FormattableStringFactory.Create(query.Format.Replace("/*instance-collation*/",
                db.Database.IsNpgsql() ? """ COLLATE "default" """ : "", StringComparison.Ordinal), query.GetArguments());
            var records = await db.Database.SqlQuery<StagedWorkerReference>(query).ToArrayAsync(token);
            var grants = records.Where(row => row.Eligible).Select(row => new WorkerJobGrant(ToIdentity(row),
                new(tenant, row.OriginPartition, row.OriginActor, row.OriginCreation), row.Worker, row.Attempt,
                row.Slot, row.AttemptNumber, row.LeaseUntil, row.Deadline)).ToArray();
            return new(grants, records.Length == limit ? ToIdentity(records[^1]) : null);
        }

        WorkerJobIdentity ToIdentity(StagedWorkerReference row) =>
            new(tenant, partition, row.Actor, row.Creation, DurableKeyJson.Read<string>(row.JobKey), row.Generation);
    }
}
