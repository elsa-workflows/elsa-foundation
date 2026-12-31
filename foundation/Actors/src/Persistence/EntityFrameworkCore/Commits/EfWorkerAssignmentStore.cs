using System.Data.Common;
using System.Linq.Expressions;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredPartition = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.PartitionEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Background jobs in a relational database.</summary>
internal sealed class EfWorkerAssignmentStore(Func<ActorDb> create) : IWorkerAssignmentStore
{
    public async Task<long> ReadTimeAsync(CancellationToken token)
    {
        await using var db = create();
        return await EngineDialect.For(db).ReadTimeAsync(db, token);
    }

    public async Task<T> ReadAsync<T>(Func<IWorkerAssignmentTransaction, CancellationToken, Task<T>> work, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await work(new EfWorkerAssignmentTransaction(snapshot.Db, snapshot.Engine, snapshot.Now), token);
    }

    public Task<T> WriteAsync<T>(Func<IWorkerAssignmentTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
        StoreTransaction.RunAsync(create, async (store, ct) =>
        {
            var jobs = new EfWorkerAssignmentTransaction(store.Db, store.Engine);
            var result = await work(jobs, ct);
            store.HasNoChanges = !jobs.HasWritten;
            return result;
        }, token);
}

/// <summary>Background jobs in the open transaction of <paramref name="db"/>.</summary>
/// <param name="snapshotTime">The moment that every query of the transaction sees. Null when each query sees the store as it is by then.</param>
internal sealed class EfWorkerAssignmentTransaction(ActorDb db, DbContext engine, long? snapshotTime = null) : IWorkerAssignmentTransaction
{
    private readonly EngineDialect _dialect = EngineDialect.For(db);

    internal bool HasWritten { get; private set; }

    private DbSet<WorkerAssignmentEntity> Jobs => engine.Set<WorkerAssignmentEntity>();
    private DbSet<StoredActor> Actors => engine.Set<StoredActor>();
    private DbSet<RootBirthEntity> Births => engine.Set<RootBirthEntity>();

    public Task<long> ReadTimeAsync(CancellationToken token) =>
        snapshotTime is { } moment ? Task.FromResult(moment) : _dialect.ReadTimeAsync(db, token);

    public Task<WorkerAttachedParent?> ReadParentAsync(WorkerJobIdentity job, string parent, CancellationToken token) =>
        ReadParentAsync(Actors.Where(actor => actor.Id == parent), job, parent, token);

    public Task<WorkerAttachedParent?> HoldParentAsync(WorkerJobIdentity job, string parent, CancellationToken token) =>
        ReadParentAsync(_dialect.HoldShared<StoredActor>(engine, "\"Id\" = {0}", parent), job, parent, token);

    private async Task<WorkerAttachedParent?> ReadParentAsync(IQueryable<StoredActor> parents, WorkerJobIdentity job, string parent,
        CancellationToken token)
    {
        var row = await (
            from actor in parents
            join birth in Births on new { actor.Tenant, actor.Reference } equals new { Tenant = (string?)birth.Tenant, Reference = (string?)birth.Reference }
            where actor.Partition == job.Partition && actor.Status == (int)InstanceStatus.Running && !actor.Retired && actor.ParkAt == null &&
                birth.Tenant == job.Tenant && birth.Partition == job.Partition && birth.Actor == parent && birth.Creation == 1
            select new { birth.Reference, birth.Fingerprint, actor.Children }).SingleOrDefaultAsync(token);
        return row?.Children is not null && ChildRegistry.Read(row.Children).Contains(new(job.Actor, job.Creation))
            ? new(parent, row.Reference, row.Fingerprint) : null;
    }

    public Task<(StoredJobActor Actor, StoredWorkerJob Job)?> ReadJobAsync(WorkerJobIdentity job, CancellationToken token) =>
        ReadJobAsync(job, hint: "", ending: "", token);

    public Task<(StoredJobActor Actor, StoredWorkerJob Job)?> HoldJobAsync(WorkerJobIdentity job, CancellationToken token) =>
        ReadJobAsync(job, _dialect.HoldHint, _dialect.ForUpdate("i", "a"), token);

    // SQL, because one statement has to hold two rows, and EF can't express that.
    private async Task<(StoredJobActor Actor, StoredWorkerJob Job)?> ReadJobAsync(WorkerJobIdentity job, string hint, string ending, CancellationToken token)
    {
        var rows = await engine.Database.SqlQueryRaw<JobRow>(_dialect.Sql($$"""
            SELECT i."Status", i."Retired", i."Suspended", i."ParkAt", i."ParkClearing", i."Header", i."Parent",
                i."Fault", i."Jobs", b."Reference", b."Fingerprint", b."Creator", b."Executable",
                a."OriginPartition", a."OriginActor", a."OriginCreation", a."Deadline", a."AttemptNumber", a."FailedAttempts", a."AvailableAt",
                a."Slot", a."Worker", a."Attempt", a."LeaseUntil", a."EnteredAt", CASE WHEN a."PendingResult" IS NULL THEN 0 ELSE 1 END AS "PendingResults", a."ReceiptUntil", a."ReceiptResult"
            FROM "elsa_engine_actor" i {{hint}}
            JOIN "elsa_engine_root" b ON b."Tenant" = i."Tenant" AND b."Reference" = i."Reference" AND b."Partition" = i."Partition" AND b."Actor" = i."Id"
            JOIN "elsa_engine_worker_assignment" a {{hint}} ON a."Tenant" = b."Tenant" AND a."Partition" = b."Partition" AND a."Actor" = b."Actor"
                AND a."Creation" = b."Creation"
            WHERE a."Tenant" = {0} AND a."Partition" = {1} AND a."Actor" = {2} AND a."Creation" = {3} AND a."Generation" = {4} AND a."JobKey" = {5}
                AND i."Header" IS NOT NULL
            {{ending}}
            """), job.Tenant, job.Partition, job.Actor, job.Creation, job.Generation, DurableKeyJson.Write(job.Key)).ToArrayAsync(token);
        return rows is [var row] ? row.Decode(job) : null;
    }

    public async Task<StoredWorkerJob?> ReadSettledJobAsync(WorkerJobIdentity job, CancellationToken token)
    {
        var row = await Find(job).Where(row => row.ReceiptUntil != null).AsNoTracking().SingleOrDefaultAsync(token);
        return row is null ? null : new(new(row.Tenant, row.OriginPartition, row.OriginActor, row.OriginCreation), row.Deadline, row.AttemptNumber,
            row.FailedAttempts, row.AvailableAt, row.Slot, row.Worker, row.Attempt, row.LeaseUntil, row.EnteredAt, row.PendingResult is not null, new(row.ReceiptUntil!.Value, row.ReceiptResult!));
    }

    public Task<Message?> ReadTicketAsync(WorkerJobIdentity job, CancellationToken token) =>
        Messages(job).ReadTicketAsync(new(job.Key, job.Generation), token);

    public async Task<string?> ReadActorStateAsync(WorkerJobIdentity job, CancellationToken token) =>
        await Actors.Where(actor => actor.Id == job.Actor).Select(actor => actor.StateWire).SingleOrDefaultAsync(token) is { } state
            ? RootSelfContent.Decode(CompressedContent.Decompress(state)) : null;

    public Task<int[]> ReadTakenSlotsAsync(WorkerJobOrigin origin, int limit, CancellationToken token) =>
        Jobs.Where(row => row.Slot != null && row.Tenant == origin.Tenant && row.OriginPartition == origin.Partition &&
                row.OriginActor == origin.Actor && row.OriginCreation == origin.Creation)
            .OrderBy(row => row.Slot).Take(limit).Select(row => row.Slot!.Value).ToArrayAsync(token);

    /// <summary>The slots that jobs of each of <paramref name="origins"/> have.</summary>
    internal async Task<ILookup<WorkerJobOrigin, int>> ReadTakenSlotsAsync(IReadOnlyCollection<WorkerJobOrigin> origins, CancellationToken token)
    {
        var tenants = origins.Select(origin => origin.Tenant).Distinct().ToArray();
        var partitions = origins.Select(origin => origin.Partition).Distinct().ToArray();
        var actors = origins.Select(origin => origin.Actor).Distinct().ToArray();
        var taken = await Jobs.Where(row => row.Slot != null && tenants.Contains(row.Tenant) && partitions.Contains(row.OriginPartition) &&
                actors.Contains(row.OriginActor))
            .Select(row => new { row.Tenant, row.OriginPartition, row.OriginActor, row.OriginCreation, Slot = row.Slot!.Value }).ToArrayAsync(token);
        return taken.ToLookup(row => new WorkerJobOrigin(row.Tenant, row.OriginPartition, row.OriginActor, row.OriginCreation), row => row.Slot);
    }

    public Task<string?> ReadPendingResultAsync(WorkerJobIdentity job, CancellationToken token) =>
        Find(job).Select(row => row.PendingResult).SingleOrDefaultAsync(token);

    public async Task<bool> TryAssignAsync(WorkerJobGrant grant, CancellationToken token)
    {
        try
        {
            await WriteAsync(Find(grant.Job).ExecuteUpdateAsync(row => row
                .SetProperty(x => x.Slot, grant.Slot).SetProperty(x => x.Worker, grant.Worker).SetProperty(x => x.Attempt, grant.Attempt)
                .SetProperty(x => x.LeaseUntil, grant.LeaseUntil).SetProperty(x => x.AttemptNumber, grant.AttemptNumber)
                .SetProperty(x => x.AvailableAt, (long?)null), token));
            return true;
        }
        // The slot is the only unique key that this changes.
        catch (DbException error) when (EfRelationalExceptionClassifier.IsUniqueConstraintViolation(error)) { return false; }
    }

    public Task EnterAsync(WorkerJobIdentity job, long at, CancellationToken token) =>
        WriteAsync(Find(job).ExecuteUpdateAsync(row => row.SetProperty(x => x.EnteredAt, at), token));

    public Task RenewLeaseAsync(WorkerJobIdentity job, long until, CancellationToken token) =>
        WriteAsync(Find(job).ExecuteUpdateAsync(row => row.SetProperty(x => x.LeaseUntil, until), token));

    public Task ReleaseAsync(WorkerJobIdentity job, int attemptNumber, int failedAttempts, long? availableAt, CancellationToken token) =>
        WriteAsync(Find(job).ExecuteUpdateAsync(row => row
            .SetProperty(x => x.Slot, (int?)null).SetProperty(x => x.Worker, (string?)null).SetProperty(x => x.Attempt, (string?)null)
            .SetProperty(x => x.LeaseUntil, (long?)null).SetProperty(x => x.EnteredAt, (long?)null)
            .SetProperty(x => x.PendingResult, (string?)null).SetProperty(x => x.AttemptNumber, attemptNumber)
            .SetProperty(x => x.FailedAttempts, failedAttempts).SetProperty(x => x.AvailableAt, availableAt), token));

    public Task SavePendingResultAsync(WorkerJobIdentity job, string payload, CancellationToken token) =>
        WriteAsync(Find(job).ExecuteUpdateAsync(row => row.SetProperty(x => x.PendingResult, payload), token));

    public async Task AcceptResultAsync(WorkerJobGrant grant, string payload, long now, WorkerResultReceipt receipt,
        CancellationToken token)
    {
        var job = grant.Job;
        await Messages(job).ReplaceTicketAsync(new(job.Key, job.Generation), payload, token);
        await WriteAsync(Find(job).ExecuteUpdateAsync(row => row
            .SetProperty(x => x.Slot, (int?)null).SetProperty(x => x.LeaseUntil, (long?)null).SetProperty(x => x.PendingResult, (string?)null)
            .SetProperty(x => x.Worker, grant.Worker).SetProperty(x => x.Attempt, grant.Attempt).SetProperty(x => x.EnteredAt, x => x.EnteredAt ?? now)
            .SetProperty(x => x.ReceiptUntil, receipt.Until).SetProperty(x => x.ReceiptResult, receipt.Digest), token));
    }

    public Task<bool> HasExpiredReceiptAsync(string tenant, long now, CancellationToken token) =>
        Jobs.AnyAsync(row => row.Tenant == tenant && row.ReceiptUntil <= now, token);

    public async Task<int> DeleteReceiptsAsync(string tenant, int limit, CancellationToken token)
    {
        var expired = _dialect.Commit.DeleteWorkerReceipts(limit);
        var deleted = await engine.Database.ExecuteSqlRawAsync(_dialect.Sql(expired), [tenant], token);
        HasWritten |= deleted > 0;
        return deleted;
    }

    // Every scan follows an index of its own from the tenant on, so that it reads at most one row more than the limit.
    public async Task<int[]?> ReadPartitionsAsync(string tenant, WorkerScan scan, int limit, CancellationToken token)
    {
        var rows = Jobs.Where(row => row.Tenant == tenant);
        var partitions = await (scan.Kind switch
        {
            WorkerScan.Jobs.Queued => Waiting(new(tenant, scan.Pool!)).OrderBy(row => row.Partition).Select(row => (int?)row.Partition),
            // A saved result keeps its slot, and the index of saved results starts with the partition. So this counts every slot.
            WorkerScan.Jobs.Staged => rows.Where(row => row.Slot != null).OrderBy(row => row.OriginPartition)
                .Select(row => row.PendingResult != null ? (int?)row.Partition : null),
            WorkerScan.Jobs.Assigned => rows.Where(row => row.Slot != null).OrderBy(row => row.OriginPartition).Select(row => (int?)row.OriginPartition),
            _ => throw new ArgumentOutOfRangeException(nameof(scan))
        }).Take(limit + 1).TagWith("jobs-in-few-partitions " + scan.Kind).ToArrayAsync(token);
        return partitions.Length > limit ? null : [.. partitions.OfType<int>()];
    }

    // One index seek for each partition, however many jobs it has. The order is that of the index: without it, PostgreSQL expects to meet a row
    // soon when it reads the whole table, and does that for each partition without jobs.
    public Task<int[]> FindPartitionsAsync(string tenant, int[] partitions, WorkerScan scan, CancellationToken token)
    {
        var rows = Jobs.Where(row => row.Tenant == tenant);
        var waiting = scan.Pool is { } pool ? Waiting(new(tenant, pool)) : rows;
        var known = engine.Set<StoredPartition>()
            .Where(partition => partitions.Contains(partition.Id));
        return (scan.Kind switch
        {
            WorkerScan.Jobs.Queued => known.Where(partition => waiting
                .Where(row => row.Partition == partition.Id).OrderBy(row => row.Partition).ThenBy(row => row.Actor).Select(row => (int?)row.Partition).FirstOrDefault() != null),
            WorkerScan.Jobs.Staged => known.Where(partition => rows
                .Where(row => row.Partition == partition.Id && row.PendingResult != null).OrderBy(row => row.Partition).ThenBy(row => row.Actor).Select(row => (int?)row.Partition).FirstOrDefault() != null),
            WorkerScan.Jobs.Assigned => known.Where(partition => rows
                .Where(row => row.OriginPartition == partition.Id && row.Slot != null).OrderBy(row => row.OriginPartition).ThenBy(row => row.OriginActor).Select(row => (int?)row.OriginPartition).FirstOrDefault() != null),
            _ => throw new ArgumentOutOfRangeException(nameof(scan))
        }).Select(partition => partition.Id).TagWith("jobs-in-partitions " + scan.Kind).ToArrayAsync(token);
    }

    public Task<int> CountWaitingAsync(JobQueue queue, int limit, CancellationToken token) =>
        Waiting(queue).OrderBy(row => row.Partition).Take(limit).CountAsync(token);

    public Task<int> CountRunningAsync(JobQueue queue, int limit, CancellationToken token) =>
        Jobs.Where(row => row.Tenant == queue.Tenant && row.Slot != null && row.Pool == queue.Pool).OrderBy(row => row.OriginPartition).Take(limit).CountAsync(token);

    public async Task<StartableJobs[]> ReadStartableAsync(JobQueue queue, long now, int limit, CancellationToken token)
    {
        var due = Waiting(queue).Where(row => row.Deadline > now && (row.AvailableAt == null || row.AvailableAt <= now)).OrderBy(row => row.Partition).Take(limit);
        var workflows = await (
            from job in due
            join birth in Births on new { job.Tenant, job.Partition, job.Actor, job.Creation }
                equals new { birth.Tenant, birth.Partition, birth.Actor, birth.Creation }
            join actor in Actors on new { Tenant = (string?)birth.Tenant, Reference = (string?)birth.Reference, birth.Partition, Id = birth.Actor }
                equals new { actor.Tenant, actor.Reference, actor.Partition, actor.Id }
            where actor.Status == (int)InstanceStatus.Running && !actor.Retired && !actor.Suspended && actor.ParkAt == null
            group job by new { job.OriginPartition, job.OriginActor, job.OriginCreation } into workflow
            select new
            {
                Waiting = workflow.Count(),
                TakenSlots = Jobs.Count(other => other.Slot != null && other.Tenant == queue.Tenant && other.OriginPartition == workflow.Key.OriginPartition &&
                    other.OriginActor == workflow.Key.OriginActor && other.OriginCreation == workflow.Key.OriginCreation)
            }).ToArrayAsync(token);
        return Array.ConvertAll(workflows, workflow => new StartableJobs(workflow.Waiting, workflow.TakenSlots));
    }

    public async Task<WaitingWorkerJob[]> ReadWaitingAsync(JobQueue queue, int partition, WorkerJobIdentity? after, int limit, CancellationToken token)
    {
        var rows = await After(Waiting(queue).Where(row => row.Partition == partition), after)
            .OrderBy(row => row.Actor).ThenBy(row => row.Creation).ThenBy(row => row.Generation).Take(limit)
            .Select(row => new
            {
                row.Actor, row.Creation, row.JobKey, row.Generation, row.AttemptNumber, row.Deadline, row.AvailableAt,
                TakenSlots = Jobs.Count(other => other.Slot != null && other.Tenant == row.Tenant && other.OriginPartition == row.OriginPartition &&
                    other.OriginActor == row.OriginActor && other.OriginCreation == row.OriginCreation)
            }).ToArrayAsync(token);
        return Array.ConvertAll(rows, row => new WaitingWorkerJob(
            new(queue.Tenant, partition, row.Actor, row.Creation, DurableKeyJson.Read<string>(row.JobKey), row.Generation),
            row.AttemptNumber, row.Deadline, row.AvailableAt, row.TakenSlots));
    }

    public async Task<PendingWorkerResult[]> ReadPendingAsync(string tenant, int partition, WorkerJobIdentity? after, int limit, CancellationToken token)
    {
        var page = After(Jobs.Where(row => row.Tenant == tenant && row.Partition == partition && row.PendingResult != null), after)
            .OrderBy(row => row.Actor).ThenBy(row => row.Creation).ThenBy(row => row.Generation).Take(limit);
        var rows = await (
            from job in page.Select(GrantRow.Read)
            join birth in Births on new { job.Tenant, job.Partition, job.Actor, job.Creation }
                equals new { birth.Tenant, birth.Partition, birth.Actor, birth.Creation } into births
            from birth in births.DefaultIfEmpty()
            join actor in Actors on new { Tenant = (string?)birth.Tenant, Reference = (string?)birth.Reference, birth.Partition, Id = birth.Actor }
                equals new { actor.Tenant, actor.Reference, actor.Partition, actor.Id } into actors
            from actor in actors.DefaultIfEmpty()
            orderby job.Actor, job.Creation, job.Generation
            select new
            {
                Grant = job,
                Status = (int?)actor.Status, Retired = (bool?)actor.Retired, Suspended = (bool?)actor.Suspended, Parked = actor.ParkAt != null,
                KeepsParkedJobs = actor.ParkAt != null && actor.ParkClearing == null
            }).ToArrayAsync(token);
        return Array.ConvertAll(rows, row => new PendingWorkerResult(row.Grant.Decode(), row.Status is { } status
            ? new JobActorState((InstanceStatus)status, row.Retired == true, row.Suspended == true, row.Parked, row.KeepsParkedJobs) : null));
    }

    public async Task<AssignedWorkerJob[]> ReadAssignedAsync(string tenant, int originPartition, ActiveWorkerCursor? after, int limit,
        CancellationToken token)
    {
        var rows = Jobs.Where(row => row.Tenant == tenant && row.OriginPartition == originPartition && row.Slot != null);
        if (after is not null)
            rows = rows.Where(row => string.Compare(row.OriginActor, after.Origin) >= 0 && (row.OriginActor != after.Origin ||
                row.OriginCreation > after.Creation || row.OriginCreation == after.Creation && row.Slot > after.Slot));
        var page = await rows.OrderBy(row => row.OriginActor).ThenBy(row => row.OriginCreation).ThenBy(row => row.Slot).Take(limit)
            .Select(GrantRow.Read).ToArrayAsync(token);
        return Array.ConvertAll(page, row => new AssignedWorkerJob(row.Decode(), row.HasPendingResult));
    }

    // The index of the waiting jobs starts with the tenant and the pool.
    private IQueryable<WorkerAssignmentEntity> Waiting(JobQueue queue) =>
        Jobs.Where(row => row.Tenant == queue.Tenant && row.Pool == queue.Pool && row.Slot == null && row.ReceiptUntil == null);

    private JobMessages Messages(WorkerJobIdentity job) => new(_dialect, engine, job.Actor);

    private IQueryable<WorkerAssignmentEntity> Find(WorkerJobIdentity job)
    {
        var key = DurableKeyJson.Write(job.Key);
        return Jobs.Where(row => row.Tenant == job.Tenant && row.Partition == job.Partition && row.Actor == job.Actor && row.Creation == job.Creation &&
            row.Generation == job.Generation && row.JobKey == key);
    }

    // The first comparison is implied by the others, but an index scan can only start from a plain one.
    private static IQueryable<WorkerAssignmentEntity> After(IQueryable<WorkerAssignmentEntity> rows, WorkerJobIdentity? after) =>
        after is null ? rows : rows.Where(row => string.Compare(row.Actor, after.Actor) >= 0 && (row.Actor != after.Actor ||
            row.Creation > after.Creation || row.Creation == after.Creation && row.Generation > after.Generation));

    /// <summary>A write to a row that the transaction holds always finds it.</summary>
    private async Task WriteAsync(Task<int> write)
    {
        if (await write != 1) throw new StoreFormatException("A background job changed while its row was held.");
        HasWritten = true;
    }
    private sealed class JobRow
    {
        public required int Status { get; init; }
        public required bool Retired { get; init; }
        public required bool Suspended { get; init; }
        public required long? ParkAt { get; init; }
        public required string? ParkClearing { get; init; }
        public required string Header { get; init; }
        public required string? Parent { get; init; }
        public required string? Fault { get; init; }
        public required string? Jobs { get; init; }
        public required string Reference { get; init; }
        public required string Fingerprint { get; init; }
        public required string Creator { get; init; }
        public required string? Executable { get; init; }
        public required int OriginPartition { get; init; }
        public required string OriginActor { get; init; }
        public required long OriginCreation { get; init; }
        public required long Deadline { get; init; }
        public required int AttemptNumber { get; init; }
        public required int FailedAttempts { get; init; }
        public required long? AvailableAt { get; init; }
        public required int? Slot { get; init; }
        public required string? Worker { get; init; }
        public required string? Attempt { get; init; }
        public required long? LeaseUntil { get; init; }
        public required long? EnteredAt { get; init; }
        /// <summary>0 or 1, because not every database can select a condition.</summary>
        public required int PendingResults { get; init; }
        public required long? ReceiptUntil { get; init; }
        public required byte[]? ReceiptResult { get; init; }

        internal (StoredJobActor Actor, StoredWorkerJob Job) Decode(WorkerJobIdentity job)
        {
            var header = DurableKeyJson.Read<EfStore.RootHeader>(Header);
            var parked = ParkAt is not null;
            return (
                new(new((InstanceStatus)Status, Retired, Suspended, parked, KeepsParkedJobs: parked && ParkClearing is null),
                    Reference, Fingerprint, Generated: Executable is null && Creator == "root:" + job.Actor, header.Model, header.TypeData, header.Labels,
                    Parent, Fault, Jobs),
                new(new(job.Tenant, OriginPartition, OriginActor, OriginCreation), Deadline, AttemptNumber, FailedAttempts, AvailableAt, Slot, Worker, Attempt,
                    LeaseUntil, EnteredAt, PendingResults != 0, ReceiptUntil is { } until ? new(until, ReceiptResult!) : null));
        }
    }

    private sealed class GrantRow
    {
        internal static readonly Expression<Func<WorkerAssignmentEntity, GrantRow>> Read = row => new()
        {
            Tenant = row.Tenant, Partition = row.Partition, Actor = row.Actor, Creation = row.Creation, JobKey = row.JobKey, Generation = row.Generation,
            OriginPartition = row.OriginPartition, OriginActor = row.OriginActor, OriginCreation = row.OriginCreation, Worker = row.Worker!,
            Attempt = row.Attempt!, Slot = row.Slot!.Value, AttemptNumber = row.AttemptNumber, LeaseUntil = row.LeaseUntil!.Value,
            Deadline = row.Deadline, HasPendingResult = row.PendingResult != null
        };

        public required string Tenant { get; init; }
        public required int Partition { get; init; }
        public required string Actor { get; init; }
        public required long Creation { get; init; }
        public required string JobKey { get; init; }
        public required long Generation { get; init; }
        public required int OriginPartition { get; init; }
        public required string OriginActor { get; init; }
        public required long OriginCreation { get; init; }
        public required string Worker { get; init; }
        public required string Attempt { get; init; }
        public required int Slot { get; init; }
        public required int AttemptNumber { get; init; }
        public required long LeaseUntil { get; init; }
        public required long Deadline { get; init; }
        public required bool HasPendingResult { get; init; }

        internal WorkerJobGrant Decode() => new(new(Tenant, Partition, Actor, Creation, DurableKeyJson.Read<string>(JobKey), Generation),
            new(Tenant, OriginPartition, OriginActor, OriginCreation), Worker, Attempt, Slot, AttemptNumber, LeaseUntil, Deadline);
    }
}
