using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private const string RootWorkerAssignmentsTable = "FoundationWorkerAssignments";

    private static string WorkerAssignmentColumns(bool sqlite)
    {
        var text = sqlite ? "TEXT" : "text COLLATE \"C\"";
        var integer = sqlite ? "INTEGER" : "bigint";
        return $"""
            "Tenant" {text} NOT NULL, "Partition" INTEGER NOT NULL, "Actor" {text} NOT NULL,
            "Creation" {integer} NOT NULL CHECK ("Creation" > 0), "Generation" {integer} NOT NULL CHECK ("Generation" >= 0),
            "JobKey" {text} NOT NULL, "Deadline" {integer} NOT NULL CHECK ("Deadline" > 0),
            "OriginPartition" INTEGER NOT NULL, "OriginActor" {text} NOT NULL,
            "OriginCreation" {integer} NOT NULL CHECK ("OriginCreation" > 0),
            "Slot" INTEGER CHECK ("Slot" > 0), "Worker" {text}, "Attempt" {text}, "LeaseUntil" {integer},
            "AttemptNumber" INTEGER NOT NULL DEFAULT 0 CHECK ("AttemptNumber" >= 0), "EnteredAt" {integer},
            "ReceiptUntil" {integer}, "ReceiptResult" {(sqlite ? "BLOB" : "bytea")},
            "PendingResult" {text},
            CHECK ("PendingResult" IS NULL OR ("ReceiptUntil" IS NULL AND "Slot" IS NOT NULL AND "EnteredAt" IS NOT NULL)),
            PRIMARY KEY ("Tenant", "Partition", "Actor", "Creation", "Generation"),
            CHECK (("ReceiptUntil" IS NULL AND "ReceiptResult" IS NULL AND
                    (("Slot" IS NULL AND "Worker" IS NULL AND "Attempt" IS NULL AND "LeaseUntil" IS NULL AND "EnteredAt" IS NULL) OR
                     ("Slot" IS NOT NULL AND "Worker" IS NOT NULL AND "Attempt" IS NOT NULL AND "LeaseUntil" IS NOT NULL AND "AttemptNumber" > 0))) OR
                ("ReceiptUntil" IS NOT NULL AND length("ReceiptResult") = 32 AND "ReceiptResult" IS NOT NULL AND "Slot" IS NULL AND
                    "Worker" IS NOT NULL AND "Attempt" IS NOT NULL AND "LeaseUntil" IS NULL AND "EnteredAt" IS NOT NULL AND "AttemptNumber" > 0))
            """;
    }

    internal static async Task InstallPostgresWorkerAssignmentsAsync(KernelDb db, CancellationToken token)
    {
        var indexes = WorkerIndexesFor(db);
        await db.Database.ExecuteSqlRawAsync($"""
            CREATE TABLE IF NOT EXISTS "{RootWorkerAssignmentsTable}" ({WorkerAssignmentColumns(sqlite: false)});
            {string.Join('\n', indexes.Select(CreatePostgresWorkerIndex))}
            """, token);
        await RequirePostgresWorkerIndexesAsync(db, indexes, token);
    }

    // The qualification host classifies its own work-carrier type. The provider takes its origin from
    // the authenticated creator, not from the type data, job arguments or a lookup of the original actor.
    internal Func<string, string, bool>? SharesWorkerJobOrigin { get; init; }

    private async Task<bool> BindWorkerJobChangesAsync(KernelDb db, QualifiedRootCheckpoint? root,
        IReadOnlyList<TurnCommit> turns, CancellationToken token)
    {
        // A terminal checkpoint closes the executing actor's registrations, including any outstanding grants.
        // Origin siblings belong to other executing actors. Accepted acknowledgements survive this cleanup.
        if (root is RootCheckpoints checkpoints)
            foreach (var checkpoint in checkpoints.Commands.OfType<RootTurnCheckpoint>())
            {
                var actor = checkpoint.Current.Actor;
                var partition = new InstanceRef(actor.Id).Partition;
                if (checkpoint.Status != InstanceStatus.Running && checkpoint.Current.Jobs is not null &&
                    checkpoint.ChildEffects?.JobPage is null)
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        DELETE FROM "FoundationWorkerAssignments"
                        WHERE "Tenant" = {checkpoint.Tenant} AND "Partition" = {partition} AND "Actor" = {actor.Id} AND "Creation" = {actor.Creation}
                            AND "ReceiptUntil" IS NULL
                        """, token);
                }
                else if (checkpoint is { TimedJob: true, Inputs: [{ Kind: Kinds.JobDeadline }, { Kind: Kinds.Job } ticket] })
                {
                    // The validated ticket carries the generation of the pair consumed by this checkpoint.
                    var expiredKey = DurableKeyJson.Write((ticket.Read<JobTicket>() ?? throw RootShape()).Key);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        DELETE FROM "FoundationWorkerAssignments"
                        WHERE "Tenant" = {checkpoint.Tenant} AND "Partition" = {partition} AND "Actor" = {actor.Id} AND "Creation" = {actor.Creation}
                            AND "Generation" = {ticket.JobGeneration} AND "JobKey" = {expiredKey} AND "ReceiptUntil" IS NULL
                        """, token);
                }
            }
        foreach (var turn in turns)
        {
            var tickets = turn.Sent.Where(message => message is { Kind: Kinds.Job, InboxScope: RootTimedJobScope }).ToArray();
            if (tickets.Length == 0) continue;
            if (root is not RootCheckpoints roots) return false;
            // Promotion carries the same authenticated birth as an ordinary first checkpoint.
            var checkpoint = roots.Commands.Select(command => command is InlineRootCheckpoint promotion ? promotion.First : command)
                .SingleOrDefault(command => command is FirstRootCheckpoint first && first.Row.Id == turn.Instance ||
                    command is RootTurnCheckpoint next && next.Current.Actor.Id == turn.Instance);
            if (checkpoint is null) return false;
            var (tenant, actor, creator) = checkpoint switch
            {
                FirstRootCheckpoint first => (first.Tenant, new CreationAddress(first.Row.Id, first.Creator.TargetCreation ?? throw RootShape()), first.Creator),
                RootTurnCheckpoint next => (next.Tenant, next.Current.Actor, null),
                _ => throw RootShape()
            };
            var partition = new InstanceRef(actor.Id).Partition;
            var origin = new WorkerJobOrigin(tenant, partition, actor.Id, actor.Creation);
            if (creator?.Start is { } start && SharesWorkerJobOrigin?.Invoke(start.Model, start.Definition) == true)
            {
                if (creator is not { BindFoundationChild: true, Sender: { } sender, SenderCreation: > 0 } || start.Parent is not null)
                    return false;
                origin = new(tenant, new InstanceRef(sender).Partition, sender, creator.SenderCreation);
            }
            foreach (var message in tickets)
            {
                var ticket = message.Read<JobTicket>();
                if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "FoundationWorkerAssignments" ("Tenant", "Partition", "Actor", "Creation", "Generation", "JobKey", "Deadline",
                        "OriginPartition", "OriginActor", "OriginCreation")
                    VALUES ({tenant}, {partition}, {actor.Id}, {actor.Creation}, {message.JobGeneration}, {DurableKeyJson.Write(ticket.Key)}, {ticket.Deadline},
                        {origin.Partition}, {origin.Actor}, {origin.Creation}) ON CONFLICT DO NOTHING
                    """, token) != 1) return false;
            }
        }
        return true;
    }

    private sealed record StoredWorkerJob(int OriginPartition, string OriginActor, long OriginCreation, long Deadline, int AttemptNumber,
        int? Slot, string? Worker, string? Attempt, long? LeaseUntil, long? EnteredAt, long? ReceiptUntil, string? Jobs,
        string? ParkProof, string? ParkResult, string? ParkHeader, bool HasPendingCompletion);

    // Only the internal worker host may call this on an eligible job. Publishing an assignment is
    // deliberately after CommitAsync. No workflow-owner epoch is carried in the reservation.
    internal Task<WorkerJobGrant?> TryGrantWorkerJobAsync(WorkerJobIdentity job, string worker, int limit,
        TimeSpan lease, CancellationToken token) => GrantWorkerJobAsync(job, worker, limit, lease, null, token);

    // A provider can pick up only the occurrence it was dispatched. After expiry the stored counter
    // remains advanced and only Elsa can issue a new occurrence against it.
    internal Task<WorkerJobGrant?> TryGrantDispatchedWorkerJobAsync(WorkerJobIdentity job, int priorAttempt, string worker,
        int limit, TimeSpan lease, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(priorAttempt);
        return GrantWorkerJobAsync(job, worker, limit, lease, priorAttempt, token);
    }

    private async Task<WorkerJobGrant?> GrantWorkerJobAsync(WorkerJobIdentity job, string worker, int limit,
        TimeSpan lease, int? priorAttempt, CancellationToken token, string? expectedPayload = null,
        WorkerCallbackBinding? childBinding = null, WorkerJobOrigin? detachedOrigin = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worker);
        if (!FoundationMetadataLimits.FitsLiveWaitName(worker)) throw new ArgumentException("Invalid worker identity.", nameof(worker));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var leaseMs = checked((long)lease.TotalMilliseconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(leaseMs, nameof(lease));
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        // Parent-before-child follows the owner cascade and retains membership through the grant commit.
        if (childBinding?.Generated?.Parent is { } parent &&
            await ReadAttachedWorkerParentAsync(db, job, parent.Actor, locked: true, token) != parent)
            return null;
        var queued = await LockWorkerJobAsync(db, job, token);
        if (queued is null || queued.Slot is not null || queued.ReceiptUntil is not null || queued.AttemptNumber == int.MaxValue ||
            priorAttempt is { } expected && queued.AttemptNumber != expected) return null;
        if (expectedPayload is not null &&
            new WorkerJobOrigin(job.Tenant, queued.OriginPartition, queued.OriginActor, queued.OriginCreation) !=
            (detachedOrigin ?? new WorkerJobOrigin(job.Tenant, job.Partition, job.Actor, job.Creation))) return null;

        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        if (now >= queued.Deadline) return null;
        if (await LockOpenWorkerJobInputsAsync(db, job, queued.Deadline, token) is not { } inputs ||
            expectedPayload is not null && inputs.Ticket.Payload != expectedPayload) return null;
        if (childBinding?.Generated is { } proof &&
            (await ReadWorkerExecutionBindingAsync(db, job, proof, token))?.Matches(childBinding) != true) return null;

        var occupied = await db.Database.SqlQuery<int>($"""
            SELECT "Slot" AS "Value" FROM "FoundationWorkerAssignments" WHERE "Slot" IS NOT NULL
                AND "Tenant" = {job.Tenant} AND "OriginPartition" = {queued.OriginPartition}
                AND "OriginActor" = {queued.OriginActor} AND "OriginCreation" = {queued.OriginCreation}
            ORDER BY "Slot" LIMIT {limit}
            """).ToArrayAsync(token);
        if (occupied.Length == limit) return null;
        var slot = 1;
        foreach (var taken in occupied)
        {
            if (taken != slot) break;
            slot++;
        }

        var attempt = Guid.NewGuid().ToString("N");
        var attemptNumber = checked(queued.AttemptNumber + 1);
        var storedKey = DurableKeyJson.Write(job.Key);
        var until = Math.Min(checked(now + leaseMs), queued.Deadline);
        try
        {
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "FoundationWorkerAssignments" SET "Slot" = {slot}, "Worker" = {worker}, "Attempt" = {attempt},
                    "LeaseUntil" = {until}, "AttemptNumber" = {attemptNumber}
                WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                    AND "Generation" = {job.Generation} AND "JobKey" = {storedKey} AND "Slot" IS NULL AND "AttemptNumber" = {queued.AttemptNumber}
                """, token) != 1) return null;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation && error.ConstraintName == OriginSlotIndex.Name)
        {
            // A different job acquired the same origin's final slot in a concurrent transaction.
            return null;
        }
        await tx.CommitAsync(token);
        return new(job, new(job.Tenant, queued.OriginPartition, queued.OriginActor, queued.OriginCreation), worker, attempt, slot, attemptNumber, until, queued.Deadline);
    }

    // Entry is a one-time claim by this attempt. The caller must take it before invoking the handler.
    // The existing schedule-to-result deadline is checked independently of the worker lease.
    internal async Task<long?> TryEnterWorkerJobAsync(WorkerJobGrant grant, CancellationToken token)
    {
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        var row = await LockWorkerJobAsync(db, grant.Job, token);
        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        if (!MatchesWorkerGrant(row, grant) || row!.EnteredAt is not null || row.LeaseUntil <= now || row.Deadline <= now) return null;
        if (!await MarkWorkerEntryAsync(db, grant, now, token)) return null;
        await tx.CommitAsync(token);
        return now;
    }

    private static async Task<bool> MarkWorkerEntryAsync(KernelDb db, WorkerJobGrant grant, long now, CancellationToken token)
    {
        var job = grant.Job;
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "FoundationWorkerAssignments" SET "EnteredAt" = {now}
            WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                AND "Generation" = {job.Generation} AND "Attempt" = {grant.Attempt} AND "EnteredAt" IS NULL
            """, token) == 1;
    }

    // The returned horizon is the worker's next expected value. A replay of an older acknowledgement
    // can observe the current horizon while the exact attempt is still live.
    internal async Task<WorkerJobGrant?> TryRenewWorkerGrantAsync(WorkerJobGrant grant, TimeSpan lease, CancellationToken token)
    {
        var leaseMs = checked((long)lease.TotalMilliseconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(leaseMs, nameof(lease));
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        var job = grant.Job;
        var row = await LockWorkerJobAsync(db, job, token, allowSuspended: true, allowParked: true);
        if (!MatchesWorkerGrant(row, grant) || row is not { LeaseUntil: { } current, ReceiptUntil: null } ||
            row.HasPendingCompletion || grant.LeaseUntil > current || !await KeepsWorkerJobAsync(db, job, row, token))
            return null;

        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        if (now >= current || now >= row.Deadline) return null;
        if (grant.LeaseUntil < current) return grant with { LeaseUntil = current };

        var until = now + Math.Min(leaseMs, row.Deadline - now);
        if (until <= current) return grant;

        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "FoundationWorkerAssignments" SET "LeaseUntil" = {until}
            WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                AND "Generation" = {job.Generation} AND "JobKey" = {DurableKeyJson.Write(job.Key)}
                AND "Attempt" = {grant.Attempt} AND "LeaseUntil" = {current} AND "ReceiptUntil" IS NULL
            """, token) != 1) return null;
        await tx.CommitAsync(token);
        return grant with { LeaseUntil = until };
    }

    // Expiring an attempt releases its slot without removing the job admission or changing its due time.
    // A replacement competes for a new grant under the current capacity. The old attempt cannot be reused.
    internal Task<bool> TryExpireWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) =>
        ClearWorkerGrantAsync(grant, (now, row) => WorkerJobGrant.MayRelease(now, row.Deadline, row.LeaseUntil, row.HasPendingCompletion), token);

    internal Task<bool> TryReleaseWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) =>
        ClearWorkerGrantAsync(grant, (now, row) => now < row.LeaseUntil && !row.HasPendingCompletion, token);

    private async Task<bool> ClearWorkerGrantAsync(WorkerJobGrant grant, Func<long, StoredWorkerJob, bool> mayClear, CancellationToken token)
    {
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        var row = await LockWorkerJobAsync(db, grant.Job, token, allowSuspended: true, allowParked: true);
        if (!MatchesWorkerGrant(row, grant) || !mayClear(await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token), row!) ||
            row.ParkProof is not null && await LockParkedWorkerJobInputsAsync(db, grant.Job, row, token) is null) return false;
        var job = grant.Job;
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "FoundationWorkerAssignments" SET "Slot" = NULL, "Worker" = NULL, "Attempt" = NULL, "LeaseUntil" = NULL, "EnteredAt" = NULL, "PendingResult" = NULL
            WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                AND "Generation" = {job.Generation} AND "Attempt" = {grant.Attempt}
            """, token) != 1) return false;
        await tx.CommitAsync(token);
        return true;
    }

    private static bool MatchesWorkerGrant([NotNullWhen(true)] StoredWorkerJob? row, WorkerJobGrant grant) => row is not null &&
        row.Slot == grant.Slot && row.Worker == grant.Worker && row.Attempt == grant.Attempt && row.AttemptNumber == grant.AttemptNumber &&
        row.Deadline == grant.Deadline && row.OriginPartition == grant.Origin.Partition && row.OriginActor == grant.Origin.Actor &&
        row.OriginCreation == grant.Origin.Creation && grant.Origin.Tenant == grant.Job.Tenant;

    private static async Task<StoredWorkerJob?> LockWorkerJobAsync(KernelDb db, WorkerJobIdentity job, CancellationToken token,
        bool allowSuspended = false, bool allowParked = false)
    {
        var storedKey = DurableKeyJson.Write(job.Key);
        FormattableString sql = $"""
            SELECT a."OriginPartition", a."OriginActor", a."OriginCreation", a."Deadline", a."AttemptNumber",
                a."Slot", a."Worker", a."Attempt", a."LeaseUntil", a."EnteredAt", a."ReceiptUntil", i."Jobs",
                CASE WHEN i."FoundationParkAt" IS NOT NULL THEN i."FoundationParkLiveJob" END AS "ParkProof",
                i."FoundationParkJobResult" AS "ParkResult",
                CASE WHEN i."FoundationParkAt" IS NOT NULL THEN i."FoundationHeader" END AS "ParkHeader",
                a."PendingResult" IS NOT NULL AS "HasPendingCompletion"
            FROM "FoundationWorkerAssignments" a JOIN "FoundationRootBirths" b ON b."Tenant" = a."Tenant"
                AND b."Partition" = a."Partition" AND b."Actor" = a."Actor" AND b."Creation" = a."Creation"
            JOIN "Instances" i ON i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
                AND i."Partition" = b."Partition" AND i."Id" = b."Actor"/*instance-collation*/
            WHERE a."Tenant" = {job.Tenant} AND a."Partition" = {job.Partition} AND a."Actor" = {job.Actor} AND a."Creation" = {job.Creation}
                AND a."Generation" = {job.Generation} AND a."JobKey" = {storedKey}
                AND NOT i."Retired" AND ({allowSuspended} OR NOT i."Suspended")
                AND ((i."Status" = {(int)InstanceStatus.Running} AND i."FoundationParkAt" IS NULL)
                    OR ({allowParked} AND i."Status" = {(int)InstanceStatus.Faulted} AND i."FoundationParkAt" IS NOT NULL
                        AND i."FoundationParkLiveJob" IS NOT NULL AND i."FoundationHeader" IS NOT NULL
                        AND i."FoundationParkClearing" IS NULL))
            """;
        var postgres = db.Database.IsNpgsql();
        // Match the Instances primary key for the point lookup. Assignment and birth identity use ordinal keys.
        var format = sql.Format.Replace("/*instance-collation*/", postgres ? """ COLLATE "default" """ : "", StringComparison.Ordinal);
        if (postgres) format += " FOR UPDATE OF i, a";
        sql = FormattableStringFactory.Create(format, sql.GetArguments());
        var row = (await db.Database.SqlQuery<StoredWorkerJob>(sql).ToArrayAsync(token)).SingleOrDefault();
        return row is not null && JobRegistry.Read(row.Jobs).Contains(new JobRegistration(job.Key, job.Generation)) ? row : null;
    }

    private static async Task<ParkedTimedJob?> LockParkedWorkerJobInputsAsync(KernelDb db, WorkerJobIdentity job,
        StoredWorkerJob row, CancellationToken token)
    {
        if (job.Creation != 1 || row.ParkProof is null || row.ParkHeader is null ||
            ParkedRegistry(WithoutConsumedJob(row.Jobs, job.Actor, row.ParkResult)) is not { } jobs ||
            ReadParkedMembership(row.ParkProof, job.Actor, jobs) is not { } members ||
            members.SingleOrDefault(member => member.Generation == job.Generation) is not { Ticket: { } ticket, Deadline: { } due } member)
            return null;

        var statements = RootLiveJobStatements.For(db);
        var rows = await statements.ReadLiveAsync(db, job.Actor, job.Partition, job.Generation, token);
        if (rows is not [var beforeDeadline, _] || beforeDeadline.Due != row.Deadline ||
            !TryReadParkedMember(rows, job.Actor, DurableKeyJson.Read<RootHeader>(row.ParkHeader).Model, new(job.Key, job.Generation), member))
            return null;
        var references = await statements.ReadLiveMetadataAsync(db, job.Actor, job.Partition, job.Generation, token);
        return DescribeLiveRootJob(references) is { Ids: [var protectedTicket, var protectedDeadline] } &&
            protectedTicket == ticket && protectedDeadline == due ? member : null;
    }

    // A job that has started may finish while its workflow is suspended or parked. Its result waits for the workflow.
    private static async Task<bool> KeepsWorkerJobAsync(KernelDb db, WorkerJobIdentity job, StoredWorkerJob row, CancellationToken token) =>
        row.ParkProof is null ? await LockOpenWorkerJobInputsAsync(db, job, row.Deadline, token) is not null
            : await LockParkedWorkerJobInputsAsync(db, job, row, token) is not null;

    private sealed record OpenWorkerJobInputs(string[] Ids, Message Ticket);

    private static async Task<OpenWorkerJobInputs?> LockOpenWorkerJobInputsAsync(
        KernelDb db, WorkerJobIdentity job, long due, CancellationToken token)
    {
        var live = await RootLiveJobStatements.For(db).ReadLiveAsync(db, job.Actor, job.Partition, job.Generation, token);
        var deadline = RootJobTicket.Deadline(job.Actor, job.Key, job.Generation, due);
        var ticketId = StoredJobId(InboxKey.Ticket(job.Actor, job.Key, job.Creation, job.Generation));
        if (live is not [var beforeDeadline, var beforeTicket] || beforeDeadline.Seq >= beforeTicket.Seq ||
            beforeDeadline.Id != StoredJobId(deadline.InboxKey) || beforeDeadline.Due != due || beforeTicket.Id != ticketId ||
            DecodeRootTimedRow(beforeDeadline) != deadline)
            return null;
        var original = DecodeRootTimedRow(beforeTicket);
        if (original.Read<JobTicket>() is not { } ticket || ticket.Key != job.Key || ticket.Deadline != due)
            return null;
        return new([beforeDeadline.Id, beforeTicket.Id], original);
    }

    private static async Task<IDbContextTransaction> OpenWorkerAssignmentTransactionAsync(KernelDb db, CancellationToken token)
    {
        if (!db.UsesRootWorkerAssignments) throw new StoreFormatException("Worker assignments require the qualification profile.");
        if (db.Database.IsNpgsql()) return await BeginPinnedRootOperationAsync(db, token) ?? throw RootShape();
        var tx = await db.Database.BeginTransactionAsync(token);
        try
        {
            await RequireSqliteOperationalFormatAsync(db, token);
            return tx;
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }
}
