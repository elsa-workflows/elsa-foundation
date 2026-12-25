using System.Data.Common;
using System.Linq.Expressions;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredPartition = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Kernel.EntityFramework;

/// <summary>Background jobs in a relational database.</summary>
internal sealed class EfWorkerAssignmentStore(Func<KernelDb> create) : IWorkerAssignmentStore
{
    public async Task<long> ReadTimeAsync(CancellationToken token)
    {
        await using var db = create();
        return await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
    }

    // SQLite reads a snapshot, which neither waits for the writer nor keeps it out.
    public async Task<T> ReadAsync<T>(Func<IWorkerAssignmentTransaction, CancellationToken, Task<T>> work, CancellationToken token)
    {
        await using var db = create();
        if (db.Database.IsSqlite()) return await EfStore.ReadSqliteRootSnapshotAsync(db, _ => RunAsync(), token);
        await using var transaction = await EfStore.BeginPinnedRootOperationAsync(db, token);
        return await RunAsync();

        async Task<T> RunAsync()
        {
            await using var jobs = new EfWorkerAssignmentTransaction(db);
            return await work(jobs, token);
        }
    }

    // Read Committed: a statement that follows a lock sees what the previous holder committed.
    public async Task<T> WriteAsync<T>(Func<IWorkerAssignmentTransaction, CancellationToken, Task<T>> work, CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await (db.Database.IsSqlite() ? EfStore.RequireSqliteOperationalFormatAsync(db, token) : RootAdmissionStatements.For(db).LockFormatAsync(db, token));
        await using var jobs = new EfWorkerAssignmentTransaction(db);
        var result = await work(jobs, token);
        // PostgreSQL waits for the disk to commit row locks, but not to roll them back.
        if (jobs.HasWritten) await transaction.CommitAsync(token);
        return result;
    }
}

/// <summary>Background jobs in the open transaction of <paramref name="db"/>.</summary>
internal sealed class EfWorkerAssignmentTransaction(KernelDb db) : IWorkerAssignmentTransaction, IAsyncDisposable
{
    private readonly EngineDialect _dialect = EngineDialect.For(db);
    private readonly ActorFoundationDbContext _engine = EngineDialect.For(db).Open(db);

    internal bool HasWritten { get; private set; }

    private DbSet<WorkerAssignmentEntity> Jobs => _engine.Set<WorkerAssignmentEntity>();
    private DbSet<StoredActor> Actors => _engine.Set<StoredActor>();
    private DbSet<RootBirthEntity> Births => _engine.Set<RootBirthEntity>();

    public ValueTask DisposeAsync() => _engine.DisposeAsync();

    public Task<long> ReadTimeAsync(CancellationToken token) => RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);

    public Task<WorkerAttachedParent?> ReadParentAsync(WorkerJobIdentity job, string parent, CancellationToken token) =>
        ReadParentAsync(Actors.Where(actor => actor.Id == parent), job, parent, token);

    public Task<WorkerAttachedParent?> HoldParentAsync(WorkerJobIdentity job, string parent, CancellationToken token) =>
        ReadParentAsync(_dialect.HoldShared<StoredActor>(_engine, "\"Id\" = {0}", parent), job, parent, token);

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
        ReadJobAsync(job, "", token);

    public Task<(StoredJobActor Actor, StoredWorkerJob Job)?> HoldJobAsync(WorkerJobIdentity job, CancellationToken token) =>
        ReadJobAsync(job, _dialect.ForUpdate("i", "a"), token);

    // SQL, because one statement has to hold two rows, and EF can't express that.
    private async Task<(StoredJobActor Actor, StoredWorkerJob Job)?> ReadJobAsync(WorkerJobIdentity job, string hold, CancellationToken token)
    {
        var rows = await _engine.Database.SqlQueryRaw<JobRow>($$"""
            SELECT i."Status", i."Retired", i."Suspended", i."ParkAt", i."ParkClearing", i."ParkLiveJob", i."ParkJobResult", i."Header", i."Parent",
                i."Fault", i."Jobs", b."Reference", b."Fingerprint", b."Creator", b."Executable",
                a."OriginPartition", a."OriginActor", a."OriginCreation", a."Deadline", a."AttemptNumber", a."FailedAttempts", a."AvailableAt",
                a."Slot", a."Worker", a."Attempt", a."LeaseUntil", a."EnteredAt", a."PendingResult" IS NOT NULL AS "HasPendingResult", a."ReceiptUntil", a."ReceiptResult"
            FROM "elsa_engine_actor" i
            JOIN "elsa_engine_root" b ON b."Tenant" = i."Tenant" AND b."Reference" = i."Reference" AND b."Partition" = i."Partition" AND b."Actor" = i."Id"
            JOIN "elsa_engine_worker_assignment" a ON a."Tenant" = b."Tenant" AND a."Partition" = b."Partition" AND a."Actor" = b."Actor"
                AND a."Creation" = b."Creation"
            WHERE a."Tenant" = {0} AND a."Partition" = {1} AND a."Actor" = {2} AND a."Creation" = {3} AND a."Generation" = {4} AND a."JobKey" = {5}
                AND i."Header" IS NOT NULL
            {{hold}}
            """, job.Tenant, job.Partition, job.Actor, job.Creation, job.Generation, DurableKeyJson.Write(job.Key)).ToArrayAsync(token);
        return rows is [var row] ? row.Decode(job) : null;
    }

    public async Task<StoredWorkerJob?> ReadSettledJobAsync(WorkerJobIdentity job, CancellationToken token)
    {
        var row = await Find(job).Where(row => row.ReceiptUntil != null).AsNoTracking().SingleOrDefaultAsync(token);
        return row is null ? null : new(new(row.Tenant, row.OriginPartition, row.OriginActor, row.OriginCreation), row.Deadline, row.AttemptNumber,
            row.FailedAttempts, row.AvailableAt, row.Slot, row.Worker, row.Attempt, row.LeaseUntil, row.EnteredAt, row.PendingResult is not null, new(row.ReceiptUntil!.Value, row.ReceiptResult!));
    }

    public async Task<Message?> ReadTicketAsync(WorkerJobIdentity job, CancellationToken token)
    {
        var id = EfStore.StoredJobId(InboxKey.Ticket(job.Actor, job.Key, job.Creation, job.Generation));
        var stored = await db.Messages.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.InboxScope == EfStore.RootTimedJobScope &&
            row.Partition == job.Partition && row.Target == job.Actor && row.JobGeneration == job.Generation && !row.Done, token);
        return stored is null ? null : EfStore.DecodeRootTimedRow(stored);
    }

    public Task<Message?> HoldTicketAsync(WorkerJobIdentity job, StoredJobActor actor, long deadline, CancellationToken token) =>
        actor.State.Parked
            ? EfStore.HoldParkedTicketAsync(db, job, actor, deadline, token)
            : EfStore.HoldOpenTicketAsync(db, job, deadline, token);

    public async Task<string?> ReadActorStateAsync(WorkerJobIdentity job, CancellationToken token) =>
        await Actors.Where(actor => actor.Id == job.Actor).Select(actor => actor.StateWire).SingleOrDefaultAsync(token) is { } state
            ? RootSelfContent.Decode(state) : null;

    public Task<int[]> ReadTakenSlotsAsync(WorkerJobOrigin origin, int limit, CancellationToken token) =>
        Jobs.Where(row => row.Slot != null && row.Tenant == origin.Tenant && row.OriginPartition == origin.Partition &&
                row.OriginActor == origin.Actor && row.OriginCreation == origin.Creation)
            .OrderBy(row => row.Slot).Take(limit).Select(row => row.Slot!.Value).ToArrayAsync(token);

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
        catch (DbException error) when (_dialect.IsDuplicateKey(error)) { return false; }
    }

    public Task EnterAsync(WorkerJobIdentity job, long at, CancellationToken token) =>
        WriteAsync(Find(job).ExecuteUpdateAsync(row => row.SetProperty(x => x.EnteredAt, at), token));

    public Task RenewLeaseAsync(WorkerJobIdentity job, long until, CancellationToken token) =>
        WriteAsync(Find(job).ExecuteUpdateAsync(row => row.SetProperty(x => x.LeaseUntil, until), token));

    public Task ReleaseAsync(WorkerJobIdentity job, int failedAttempts, long? availableAt, CancellationToken token) =>
        WriteAsync(Find(job).ExecuteUpdateAsync(row => row
            .SetProperty(x => x.Slot, (int?)null).SetProperty(x => x.Worker, (string?)null).SetProperty(x => x.Attempt, (string?)null)
            .SetProperty(x => x.LeaseUntil, (long?)null).SetProperty(x => x.EnteredAt, (long?)null)
            .SetProperty(x => x.PendingResult, (string?)null).SetProperty(x => x.FailedAttempts, failedAttempts)
            .SetProperty(x => x.AvailableAt, availableAt), token));

    public Task SavePendingResultAsync(WorkerJobIdentity job, string payload, CancellationToken token) =>
        WriteAsync(Find(job).ExecuteUpdateAsync(row => row.SetProperty(x => x.PendingResult, payload), token));

    public async Task AcceptResultAsync(WorkerJobIdentity job, StoredJobActor actor, string payload, WorkerResultReceipt receipt,
        CancellationToken token)
    {
        await EfStore.ReplaceTicketWithResultAsync(db, job, actor.State.Parked, payload, token);
        await WriteAsync(Find(job).ExecuteUpdateAsync(row => row
            .SetProperty(x => x.Slot, (int?)null).SetProperty(x => x.LeaseUntil, (long?)null).SetProperty(x => x.PendingResult, (string?)null)
            .SetProperty(x => x.ReceiptUntil, receipt.Until).SetProperty(x => x.ReceiptResult, receipt.Digest), token));
    }

    public Task<bool> HasExpiredReceiptAsync(string tenant, long now, CancellationToken token) =>
        Jobs.AnyAsync(row => row.Tenant == tenant && row.ReceiptUntil <= now, token);

    public async Task<int> DeleteReceiptsAsync(string tenant, long now, int limit, CancellationToken token)
    {
        var deleted = await _engine.Database.ExecuteSqlRawAsync(_dialect.DeleteJobReceipts, [tenant, now, limit], token);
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

    // One index seek for each partition, however many jobs it has.
    public Task<int[]> FindPartitionsAsync(string tenant, int[] partitions, WorkerScan scan, CancellationToken token)
    {
        var rows = Jobs.Where(row => row.Tenant == tenant);
        var waiting = scan.Pool is { } pool ? Waiting(new(tenant, pool)) : rows;
        var known = _engine.Set<StoredPartition>()
            .Where(partition => partitions.Contains(partition.Id));
        return (scan.Kind switch
        {
            WorkerScan.Jobs.Queued => known.Where(partition => waiting
                .Where(row => row.Partition == partition.Id).Select(row => (int?)row.Partition).FirstOrDefault() != null),
            WorkerScan.Jobs.Staged => known.Where(partition => rows
                .Where(row => row.Partition == partition.Id && row.PendingResult != null).Select(row => (int?)row.Partition).FirstOrDefault() != null),
            WorkerScan.Jobs.Assigned => known.Where(partition => rows
                .Where(row => row.OriginPartition == partition.Id && row.Slot != null).Select(row => (int?)row.OriginPartition).FirstOrDefault() != null),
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
                KeepsParkedJobs = actor.ParkAt != null && actor.ParkLiveJob != null && actor.ParkClearing == null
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
        public required string? ParkLiveJob { get; init; }
        public required string? ParkJobResult { get; init; }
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
        public required bool HasPendingResult { get; init; }
        public required long? ReceiptUntil { get; init; }
        public required byte[]? ReceiptResult { get; init; }

        internal (StoredJobActor Actor, StoredWorkerJob Job) Decode(WorkerJobIdentity job)
        {
            var header = DurableKeyJson.Read<EfStore.RootHeader>(Header);
            var parked = ParkAt is not null;
            return (
                new(new((InstanceStatus)Status, Retired, Suspended, parked, KeepsParkedJobs: parked && ParkLiveJob is not null && ParkClearing is null),
                    Reference, Fingerprint, Generated: Executable is null && Creator == "root:" + job.Actor, header.Model, header.TypeData, header.Labels,
                    Parent, Fault, Jobs, ParkLiveJob, ParkJobResult),
                new(new(job.Tenant, OriginPartition, OriginActor, OriginCreation), Deadline, AttemptNumber, FailedAttempts, AvailableAt, Slot, Worker, Attempt,
                    LeaseUntil, EnteredAt, HasPendingResult, ReceiptUntil is { } until ? new(until, ReceiptResult!) : null));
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
