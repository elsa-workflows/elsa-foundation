using System.Data.Common;
using System.Reflection;
using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Contract = Kernel.Foundation.Contracts;
using Grant = Kernel.EntityFramework.EfStore.WorkerJobGrant;
using Identity = Kernel.EntityFramework.EfStore.WorkerJobIdentity;
using Origin = Kernel.EntityFramework.EfStore.WorkerJobOrigin;

namespace Kernel.Native.Run;

internal static class WorkerAssignmentAdmissionChecks
{
    private const string Kind = "assigned-work-fixture";
    private const string Tenant = "worker-assignment";
    private const string JobKey = "fixture-job";
    private const string Injected = "Rollback the assigned-work fixture transaction.";

    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = budget.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("worker-assignment-");
        try
        {
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres) options.UseNpgsql(Environment.GetEnvironmentVariable("QA_STOCK_PARK_POSTGRES") ??
                throw new InvalidOperationException("Set a fresh private PostgreSQL fixture database."));
            else options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory!.FullName, "assignments.db"), ForeignKeys = true }.ToString());
            var observe = new TransactionProbe();
            var txProbe = new BeginProbe();
            options.AddInterceptors(observe, txProbe);
            var definitions = new SqliteAdmissionDefinitions();
            var eventHost = new RootPublicEventHost(Kind, false);
            KernelDb Open() => postgres ? KernelDb.ForPostgresWorkerAssignmentsQualification(options.Options, eventHost)
                : KernelDb.ForSqliteRootRuntime(options.Options, definitions, StoreFormat.RootWorkerAssignmentsQualification, eventHost);
            var actor = new FixtureActor();
            EfStore Store() => new(Open, postgres, fenceInBatch)
            {
                CommitSql = CommitSql.Owned,
                SharesWorkerJobOrigin = (type, data) => type == Kind && data == "carrier"
            };
            var store = Store();
            await using (var db = Open())
            {
                if (postgres)
                {
                    Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "PostgreSQL starts empty");
                    await store.CreateAsync(1);
                    await store.InstallPreviewRootSchemaAsync(token);
                }
                else await EfStore.InstallSqliteShippedAsync(db, 1, token);
            }
            var pg = new PostgresRootAdmission(Open, TimeSpan.FromMinutes(1));
            var sqlite = new SqliteRootAdmission(Open, TimeSpan.FromMinutes(1), definitions);
            var bound = EmbeddedTenant.Bind(Tenant);
            var rollback = await StartAsync("atomic-birth", "waiting");
            var expectedRollback = false;
            Exception? commitError = null;
            var proxy = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
            var control = (PostgresRootParkOpeningChecks.ObservedCommit)(object)proxy;
            control.Store = store;
            control.Write = async (batch, ct) =>
            {
                try { return await ObserveCommitAsync(batch, ct); }
                catch (Exception error) { commitError = error; throw; }
            };

            async ValueTask<Committed> ObserveCommitAsync(CommitBatch batch, CancellationToken ct)
            {
                if (!expectedRollback && batch.Turns.Any(turn => turn.Sent.Any(message => message.Kind == Kinds.Job)))
                {
                    observe.AbortAdmission = true;
                    try
                    {
                        await store.CommitAsync(batch, ct);
                        throw new InvalidOperationException("Expected the admission transaction to roll back.");
                    }
                    catch (Exception error) when (!observe.AbortAdmission && error.ToString().Contains(Injected, StringComparison.Ordinal))
                    {
                        Check((await ReadAssignmentsAsync()).Length == 0 && await store.ReadFirstRootAsync(Tenant, rollback.Id, ct) is null,
                            "the rolled-back admission publishes neither checkpoint nor queued job");
                        expectedRollback = true;
                    }
                }
                return await store.CommitAsync(batch, ct);
            }

            Grant firstGrant;
            long firstEntry;
            long firstEpoch;
            await using (var owner = await TakeAsync(store, proxy, "original"))
            {
                firstEpoch = owner.EpochOf(0);
                await DriveAsync(owner, async () => (await ReadAssignmentsAsync()).Length == 1);
                var only = (await ReadAssignmentsAsync()).Single();
                Check(expectedRollback && only.Slot is null && only.Actor == only.OriginActor && only.Creation == only.OriginCreation,
                    "successful waiting-job admission queues the exact originating workflow without granting capacity");
                var first = await CreateRetiredOriginAsync(owner, "origin-one");
                firstGrant = await RaceAsync(first, rollbackWinner: false);
                firstEntry = await store.TryEnterWorkerJobAsync(firstGrant, token) ??
                    throw new InvalidOperationException("The committed final-slot winner must acquire its entry once.");
                Check(await store.TryEnterWorkerJobAsync(firstGrant, token) is null && firstEntry < firstGrant.LeaseUntil,
                    "the committed before-deadline grant authorizes only one entry");
                var second = await CreateRetiredOriginAsync(owner, "origin-two");
                await RaceAsync(second, rollbackWinner: true);
                Check(actor.Entries == 0, "the workflow owner never starts a qualification job through the legacy local driver");
            }

            var replacementStore = Store();
            await using (var replacement = await TakeAsync(replacementStore, replacementStore, "replacement"))
            {
                var row = (await ReadAssignmentsAsync()).Single(job => job.Actor == firstGrant.Job.Actor);
                Check(replacement.EpochOf(0) > firstEpoch && row.Attempt == firstGrant.Attempt && row.Worker == firstGrant.Worker &&
                    row.Slot == firstGrant.Slot && row.LeaseUntil == firstGrant.LeaseUntil && row.Deadline == firstGrant.Deadline &&
                    row.AttemptNumber == 1 && row.EnteredAt == firstEntry &&
                    await replacementStore.TryEnterWorkerJobAsync(firstGrant, token) is null,
                    "owner transfer preserves the worker assignment, single entry and admitted deadline");
                Check(await replacementStore.TryGrantWorkerJobAsync(firstGrant.Job with { Creation = firstGrant.Job.Creation + 1 },
                    "wrong-incarnation", 2, TimeSpan.FromMinutes(1), token) is null,
                    "a different creation at the same physical address cannot borrow the assignment");
                await ReplaceExpiredAttemptAsync(replacementStore);
            }
            return 0;

            async Task ReplaceExpiredAttemptAsync(EfStore backing)
            {
                var row = (await ReadAssignmentsAsync()).Single(job => job.Actor == job.OriginActor);
                var identity = new Identity(Tenant, row.Partition, row.Actor, row.Creation, JobKey, row.Generation);
                var lost = await backing.TryGrantWorkerJobAsync(identity, "lost-worker", 2, TimeSpan.FromSeconds(3), token) ??
                    throw new InvalidOperationException("Expected a real first grant for the loss control.");
                Check((await ReadAssignmentsAsync()).Single(job => job.Actor == row.Actor).EnteredAt is null &&
                    await backing.TryEnterWorkerJobAsync(lost with { Worker = "other-worker" }, token) is null,
                    "an admitted grant exists before entry and a different worker cannot use it");
                Check(await backing.TryEnterWorkerJobAsync(lost, token) is { } entered && entered < lost.LeaseUntil &&
                    !await backing.TryExpireWorkerGrantAsync(lost, token), "a live entered worker's lease cannot be invalidated early");
                while (await backing.ReadRootTimedJobPublicationTimeAsync(token) < lost.LeaseUntil) await Task.Delay(20, token);
                Check(await backing.TryExpireWorkerGrantAsync(lost, token) && !await backing.TryExpireWorkerGrantAsync(lost, token) &&
                    await backing.TryEnterWorkerJobAsync(lost, token) is null,
                    "the provider lease invalidates the attempt and releases its slot once without replaying it");
                var next = await backing.TryGrantWorkerJobAsync(identity, "replacement-worker", 2, TimeSpan.FromMinutes(1), token);
                Check(next is not null && next.Job == lost.Job && next.Origin == lost.Origin && next.Deadline == lost.Deadline &&
                    next.AttemptNumber == lost.AttemptNumber + 1 && next.Attempt != lost.Attempt && next.Slot == lost.Slot &&
                    !await backing.TryExpireWorkerGrantAsync(lost, token) && await backing.TryEnterWorkerJobAsync(lost, token) is null &&
                    await backing.TryEnterWorkerJobAsync(next, token) is not null,
                    "worker loss replaces only the attempt while the same logical job and original deadline remain");
            }

            async Task<Contract.ActorRef> StartAsync(string operation, string data)
            {
                var spec = new StartSpec(Kind, data);
                return postgres ? new((await pg.AdmitAsync(Tenant, operation, spec, cancellationToken: token)).Reference)
                    : (await sqlite.StartAsync(Tenant, operation, spec, null, null, token)).Actor!.Value;
            }

            async Task<AdmissionRow[]> CreateRetiredOriginAsync(Worker owner, string operation)
            {
                var parent = await StartAsync(operation, "parent");
                await DriveAsync(owner, async () => (await store.ReadFirstRootAsync(Tenant, parent.Id, token))?.TerminalRevision == 1);
                var ended = (await store.ReadFirstRootAsync(Tenant, parent.Id, token))!;
                await using var cursorDb = Open();
                var cursor = postgres ? await pg.OpenJournalCursorAsync(token)
                    : await SqliteRootAdmission.ReadSelectionCursorAsync(cursorDb, token);
                var selection = PostgresRootSelection.SealTerminal(cursor, Tenant, parent.Id, ended.TerminalRevision!.Value, ended.TerminalAt!.Value);
                var deletion = postgres
                    ? await new PostgresRootIngress(pg, Kind, (_, _) => true, (_, _) => true).SendAsync(bound, new Contract.Target.Ref(parent),
                        operation + "-retire", Contract.Kinds.Delete, Json.Write(new Contract.OperatorCommand(selection)), cancellationToken: token)
                    : await sqlite.OperateAsync(Tenant, parent, operation + "-retire", Contract.Kinds.Delete, selection, null, null, token);
                Check(deletion.Outcome == Contract.AdmissionOutcome.Accepted, "ordinary operator admission accepts retirement of the exact parent");
                await DriveAsync(owner, async () => (await ReadAssignmentsAsync()).Count(job => job.OriginActor == ended.Actor.Id) == 3 &&
                    await store.ReadFirstRootAsync(Tenant, parent.Id, token) is null);
                var jobs = (await ReadAssignmentsAsync()).Where(job => job.OriginActor == ended.Actor.Id).OrderBy(job => job.Actor, StringComparer.Ordinal).ToArray();
                Check(jobs.All(job => job is { Creation: 1, OriginCreation: 1, Generation: 0, Slot: null } &&
                        job.Actor != job.OriginActor && job.JobKey == DurableKeyJson.Write(JobKey)) &&
                    jobs.Select(job => job.Actor).Distinct().Count() == 3,
                    "three exact queued siblings retain the authenticated retired origin and use no slots");
                return jobs;
            }

            async Task<Grant> RaceAsync(AdmissionRow[] jobs, bool rollbackWinner)
            {
                Check(await AssignAsync(jobs[0] with { Creation = jobs[0].Creation + 1 }, "stale-creation") is null &&
                    await AssignAsync(jobs[0] with { Generation = jobs[0].Generation + 1 }, "stale-generation") is null,
                    "an unassigned job with free slots refuses the wrong incarnation and generation");
                var first = await AssignAsync(jobs[0], "already-active");
                Check(first is { Slot: 1 }, "the first committed assignment occupies slot one");
                observe.HoldGrant = true;
                observe.RollBackGrant = rollbackWinner;
                var contender = AssignAsync(jobs[1], "first-contender");
                await observe.GrantWritten.Task.WaitAsync(token);
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var challenger = Task.Run(async () =>
                {
                    txProbe.Signal.Value = started;
                    return await AssignAsync(jobs[2], "second-contender");
                }, token);
                try
                {
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
                    if (postgres)
                    {
                        await using var verify = Open();
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        while (!await verify.Database.SqlQueryRaw<bool>("""
                            SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname=current_database() AND pid<>pg_backend_pid()
                              AND wait_event_type='Lock' AND cardinality(pg_blocking_pids(pid))>0 AND query LIKE 'UPDATE "FoundationWorkerAssignments"%') AS "Value"
                            """).SingleAsync(timeout.Token))
                            await Task.Delay(10, timeout.Token);
                    }
                    Check(!contender.IsCompleted && !challenger.IsCompleted, postgres ?
                        "PostgreSQL second assignment update is waiting on a database lock before first release" :
                        "SQLite second assignment requests its transaction before first release");
                    var visible = (await ReadAssignmentsAsync()).Where(job => job.OriginActor == jobs[0].OriginActor).ToArray();
                    Check(!contender.IsCompleted && visible.Count(job => job.Slot is not null) == 1,
                        "the assignment is not published while its provider transaction is uncommitted");
                }
                finally { observe.ReleaseGrant.TrySetResult(); }
                Grant? winner;
                if (rollbackWinner)
                {
                    try
                    {
                        await contender;
                        throw new InvalidOperationException("Expected the held grant to roll back.");
                    }
                    catch (Exception error) when (error.ToString().Contains(Injected, StringComparison.Ordinal)) { }
                    winner = await challenger;
                    Check(winner is { Slot: 2, Worker: "second-contender" }, "rollback frees the final slot for the queued contender");
                }
                else
                {
                    winner = await contender;
                    Check(winner is { Slot: 2, Worker: "first-contender" } && await challenger is null,
                        "two different jobs racing the final slot publish only the committed winner");
                }
                var origin = new Origin(Tenant, jobs[0].OriginPartition, jobs[0].OriginActor, jobs[0].OriginCreation);
                Check(winner!.Origin == origin && (await ReadAssignmentsAsync()).Count(job => job.OriginActor == origin.Actor && job.Slot is not null) == 2,
                    "the retired origin has exactly two active grants across its distinct executing actors");
                observe.Reset();
                return winner;
            }

            Task<Grant?> AssignAsync(AdmissionRow job, string worker) => Store().TryGrantWorkerJobAsync(
                new Identity(Tenant, job.Partition, job.Actor, job.Creation, JobKey, job.Generation), worker, 2, TimeSpan.FromMinutes(1), token);

            async Task<AdmissionRow[]> ReadAssignmentsAsync()
            {
                await using var db = Open();
                return await db.Database.SqlQuery<AdmissionRow>($"""
                    SELECT "Partition", "Actor", "Creation", "Generation", "JobKey", "Deadline", "OriginPartition", "OriginActor", "OriginCreation",
                        "Slot", "Worker", "Attempt", "LeaseUntil", "AttemptNumber", "EnteredAt" FROM "FoundationWorkerAssignments" WHERE "Tenant" = {Tenant}
                    """).ToArrayAsync(token);
            }

            async Task<Worker> TakeAsync(EfStore backing, IKernelStore writer, string node)
            {
                await backing.EnableRootSelfSendsAsync(token);
                await backing.EnableRootJobsAsync(token);
                await backing.EnableRootChildrenAsync(token);
                var roots = postgres ? backing.BindWorkerNode(actor.Withholds) : backing.BindSqliteWorkerNode(actor.Withholds);
                var adapter = new ActorAdapter(backing.WorkerHeaders(roots), actor, backing.RootSelfIssuer,
                    rootJobHandle: backing.RootJobHandle, rootTimedJobClock: backing.ReadRootTimedJobPublicationTimeAsync);
                var worker = new Worker(node, 0, writer, adapter, new WorkerOptions { Lease = TimeSpan.FromSeconds(35), PassTurnBudget = 1 });
                if (await new DurableHost([worker]).ActivateAsync(0, token) == worker) return worker;
                await worker.DisposeAsync();
                throw new InvalidOperationException("The assignment fixture must own the partition.");
            }

            async Task DriveAsync(Worker owner, Func<Task<bool>> condition)
            {
                while (!await condition())
                {
                    await owner.WokenAsync(null, token);
                    await owner.RunAsync(token);
                    if (!owner.Owns) throw new InvalidOperationException("The fixture lost its fence.", commitError);
                    if (!await condition()) await Task.Delay(20, token);
                }
            }
        }
        finally { directory?.Delete(recursive: true); }
    }

    private sealed record AdmissionRow(int Partition, string Actor, long Creation, long Generation, string JobKey, long Deadline,
        int OriginPartition, string OriginActor, long OriginCreation, int? Slot, string? Worker, string? Attempt, long? LeaseUntil, int AttemptNumber, long? EnteredAt);

    private static void Check(bool success, string witness)
    {
        if (!success) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
    }

    private sealed class TransactionProbe : DbCommandInterceptor
    {
        internal bool AbortAdmission { get; set; }
        internal bool HoldGrant { get; set; }
        internal bool RollBackGrant { get; set; }
        internal TaskCompletionSource GrantWritten { get; private set; } = NewSignal();
        internal TaskCompletionSource ReleaseGrant { get; private set; } = NewSignal();

        internal void Reset() => (GrantWritten, ReleaseGrant) = (NewSignal(), NewSignal());
        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (AbortAdmission && command.CommandText.StartsWith("INSERT INTO \"FoundationWorkerAssignments\"", StringComparison.Ordinal))
            {
                Check(command.Transaction is not null && result == 1, "the queued record is written inside the real checkpoint transaction");
                AbortAdmission = false;
                throw new InvalidOperationException(Injected);
            }
            if (HoldGrant && command.CommandText.StartsWith("UPDATE \"FoundationWorkerAssignments\"", StringComparison.Ordinal) &&
                command.Parameters.Cast<DbParameter>().Any(parameter => Equals(parameter.Value, "first-contender")))
            {
                HoldGrant = false;
                GrantWritten.SetResult();
                await ReleaseGrant.Task.WaitAsync(cancellationToken);
                if (RollBackGrant) throw new InvalidOperationException(Injected);
            }
            return result;
        }
    }

    private sealed class BeginProbe : DbTransactionInterceptor
    {
        internal AsyncLocal<TaskCompletionSource?> Signal { get; } = new();
        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            Signal.Value?.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }

    private sealed class FixtureActor : Contract.IActorType
    {
        internal int Entries { get; private set; }
        public string Type => Kind;
        public bool Withholds(Contract.ActorHeader header) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) =>
            new([], [new Contract.JobSpec(JobKey, null) { Deadline = Json.Read<long>(state) }], []);
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token)
        {
            Entries++;
            throw new InvalidOperationException("An unassigned driver must not enter this actor.");
        }

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            if (turn.Header.TypeData == "parent")
            {
                for (var index = 0; index < 3; index++) turn.Start(new(Kind, "carrier"), detached: true);
                turn.End(Contract.ActorStatus.Finished);
            }
            else
            {
                var timeout = TimeSpan.FromMinutes(2);
                turn.StartJob(JobKey, null, timeout);
                turn.State = Json.Write(checked(turn.Now + (long)timeout.TotalMilliseconds));
            }
            return ValueTask.CompletedTask;
        }
    }
}
