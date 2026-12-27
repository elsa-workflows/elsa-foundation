using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;
using WorkerAssignmentEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.WorkerAssignmentEntity;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class WorkerReceiptCleanupChecks
{
    private const string Tenant = "worker-receipt-cleanup";
    private const string OtherTenant = "worker-receipt-other";
    private const string Kind = "worker-receipt-probe";
    private const string JobKey = "work";
    private const string ReportJob = "report";
    private const string RefillJob = "refill";
    private const long Due = 10000;
    private const long Future = 4_000_000_000_000;

    internal static async Task<int> RunAsync(bool server)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var directory = server ? null : Directory.CreateTempSubdirectory("worker-receipt-cleanup-");
        try
        {
            var path = directory is null ? null : Path.Combine(directory.FullName, "receipts.db");
            var probe = new HeldCleanup();
            var options = new DbContextOptionsBuilder<EngineDb>().AddInterceptors(probe.Commands, probe);
            if (server)
                options.UseServer(ServerDatabase.Connection);
            else
                options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path!, Pooling = false }.ToString());
            var eventHost = new RootPublicEventHost(Kind);
            EngineDb Open() => new EngineDb(options.Options, eventHost);
            var store = new EfStore(Open);
            IWorkerJobStore jobs = store.WorkerJobs;

            await using (var db = Open())
            {
                if (server) Check(await ServerDatabase.IsEmptyAsync(db, token), "the database starts empty");
                await ProductStore.PrepareAsync(db, token);

                var openCount = server && ServerDatabase.IsMySql ? 2048 : 1;
                await using (var engine = EngineDialect.For(db).Open(db))
                {
                    engine.AddRange(Enumerable.Range(1, openCount).Select(i => new WorkerAssignmentEntity
                    {
                        Tenant = Tenant, Actor = "open" + i, Creation = 1, JobKey = "\"work\"", Deadline = Future,
                        OriginActor = "open" + i, OriginCreation = 1
                    }));
                    await engine.SaveChangesAsync(token);
                }
                await SeedReceiptsAsync(db, Tenant, "due", Due, 65, token);
                await SeedReceiptsAsync(db, OtherTenant, "due", Due, 1, token);
                await SeedReceiptsAsync(db, Tenant, "future", Future, 1, token);
                Check(await jobs.SweepWorkerReceiptsAsync(Tenant, 64, token) == 64 &&
                    await CountReceiptsAsync(db, Tenant, Due, token) == 1, "one cleanup call removes at most one page");
                if (server && ServerDatabase.IsMySql)
                {
                    var plan = probe.Plan ?? [];
                    Check(plan.Contains("range IX_elsa_engine_worker_assignment_ReceiptDue"),
                        $"MySQL selects a receipt range past the open assignments ({string.Join(" | ", plan)})");
                }
                if (!server)
                {
                    var plan = probe.Plan ?? [];
                    Check(plan.Any(line => line.Contains("USING INTEGER PRIMARY KEY (rowid=?)", StringComparison.Ordinal)) &&
                        plan.Count(line => line.Contains("IX_elsa_engine_worker_assignment_ReceiptDue", StringComparison.Ordinal)) == 1,
                        $"SQLite deletes by rowid and uses the receipt expiry index only to select the page ({string.Join(" | ", plan)})");
                }
                Check(await jobs.SweepWorkerReceiptsAsync(Tenant, 64, token) == 1 &&
                    await jobs.SweepWorkerReceiptsAsync(Tenant, 64, token) == 0 &&
                    await CountReceiptsAsync(db, Tenant, Due, token) == 0 &&
                    await CountReceiptsAsync(db, OtherTenant, Due, token) == 1 &&
                    await CountReceiptsAsync(db, Tenant, Future, token) == 1,
                    "the last page drains exactly once and preserves a live receipt and the same key in another tenant");

                await using (var engine = EngineDialect.For(db).Open(db))
                {
                    var open = engine.Set<WorkerAssignmentEntity>().Where(row => row.Tenant == Tenant && row.ReceiptUntil == null);
                    Check(await open.ExecuteDeleteAsync(token) == openCount, "cleanup preserved every open assignment");
                }

                const string boundary = "worker-receipt-boundary";
                await SeedReceiptsAsync(db, boundary, "at", Due, 1, token);
                await SeedReceiptsAsync(db, boundary, "after", Due + 1, 1, token);
                var assignments = new EfWorkerAssignmentStore(Open);
                Check(await assignments.ReadAsync(async (jobs, ct) =>
                    !await jobs.HasExpiredReceiptAsync(boundary, Due - 1, ct) && await jobs.HasExpiredReceiptAsync(boundary, Due, ct), token),
                    "the preflight first sees an expired receipt at its exact cutoff");
                // Pin only the sweep's clock. Both rows are in the past by the wall clock.
                probe.ClockToPin = EngineDialect.For(db).Clock;
                Check(await jobs.SweepWorkerReceiptsAsync(boundary, 64, token) == 1 &&
                    await CountReceiptsAsync(db, boundary, Due, token) == 0 &&
                    await CountReceiptsAsync(db, boundary, Due + 1, token) == 1,
                    "cleanup removes a receipt at its exact cutoff and keeps the next millisecond");
                probe.ClockToPin = null;

                if (server)
                {
                    // Hold the oldest receipt on a different connection. The next one must still be swept.
                    await SeedReceiptsAsync(db, boundary, "next", Due + 2, 1, token);
                    await using var held = await db.Database.BeginTransactionAsync(token);
                    var locked = await db.Database.SqlQuery<long>($"""
                        SELECT "ReceiptUntil" AS "Value" FROM "elsa_engine_worker_assignment"
                        WHERE "Tenant"={boundary} AND "Partition"=0 AND "Actor"='after1' AND "Creation"=1 AND "Generation"=0
                        FOR UPDATE
                        """).ToArrayAsync(token);
                    Check(locked is [Due + 1], "the other transaction holds the oldest receipt");
                    var sweep = jobs.SweepWorkerReceiptsAsync(boundary, 1, token);
                    int deleted;
                    try { deleted = await sweep.WaitAsync(TimeSpan.FromSeconds(4), token); }
                    finally
                    {
                        await held.RollbackAsync(token);
                        await sweep;
                    }
                    Check(deleted == 1 && await CountReceiptsAsync(db, boundary, Due + 1, token) == 1 &&
                        await CountReceiptsAsync(db, boundary, Due + 2, token) == 0,
                        "cleanup skips the held receipt and deletes the next one without waiting");
                }
            }

            await store.PrepareOwnerAsync(token);
            var actor = new ProbeActor();
            var roots = store.BindWorkerNode(actor.Withholds);
            var adapter = new ActorAdapter(store.WorkerHeaders(roots), actor, store.RootSelfIssuer,
                rootJobHandle: store.RootJobHandle, rootTimedJobClock: store.ReadRootTimedJobPublicationTimeAsync);
            var workerOptions = new WorkerOptions { Partitions = 1, Lease = TimeSpan.FromSeconds(40) };
            await using var owner = Worker.ForNode("receipt-owner", store, adapter, workerOptions);
            await owner.GainSetAsync([0], token);
            Check(owner.Holds(0), "the owner has the physical partition");

            var scope = Elsa.Workflows.Engine.TestSupport.ContractScopes.Bind(Tenant);
            var starts = server
                ? ServerHosting.CreateRequests(Open, "receipt-owner", Kind, protectRootStart: Protect)
                    .BindProtectedRootStarts(scope)
                : SqliteEmbeddedHosting.CreateRequests(path!, "receipt-owner", Kind, protectRootStart: Protect)
                    .BindProtectedRootStarts(scope);
            var startSpec = new ActorCore.StartSpec(Kind, "initial", Labels: new Dictionary<string, string> { ["executable"] = Kind });
            var admission = await starts.StartAsync("receipt-expiry", startSpec, token);
            Check(admission is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "the root is admitted by the protected start path");
            var reference = admission!.Actor!.Value.Id;
            await DriveAsync(async () => (await jobs.ReadQueuedWorkerJobsAsync(new(Tenant, JobPool.Default), 0, null, 24, token)).Jobs.Length == 1, token);
            var queued = (await jobs.ReadQueuedWorkerJobsAsync(new(Tenant, JobPool.Default), 0, null, 24, token)).Jobs.Single();
            var dispatch = await jobs.ReadQueuedWorkerDispatchAsync(queued, null, token) ??
                throw new InvalidOperationException("The committed ticket could not be routed.");
            var abandoned = await jobs.TryGrantDispatchedWorkerJobAsync(dispatch,
                "local-11111111111111111111111111111111", 1, TimeSpan.FromSeconds(5), token) ??
                throw new InvalidOperationException("The local reservation could not be committed.");
            Check(abandoned is { Slot: 1, AttemptNumber: 1 } && actor.Entries == 0 && abandoned.LeaseUntil < abandoned.Deadline,
                "the first attempt holds the slot without entering and has a live job deadline");

            await using var reader = Open();
            await SeedReceiptsAsync(reader, Tenant, "held", Due, 65, token);
            var errors = new ConcurrentQueue<Exception>();
            var results = new QualifiedWorkerResults();
            results.Attach(store, owner, new Watchdog(TimeSpan.FromSeconds(20),
                message => errors.Enqueue(new InvalidOperationException(message))), _ => { });
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            probe.Arm();
            var pickup = CheckJobWorkers.For(Tenant, actor, (route, _) => ValueTask.FromResult(route.Queued.Job == queued.Job),
                TimeSpan.FromSeconds(8));
            var loop = pickup.RunAsync(store.WorkerJobs, adapter, results.AcceptStagedAsync, 1, owner.Holds,
                () => stop.IsCancellationRequested, errors.Enqueue, TimeSpan.FromMilliseconds(150), stop.Token);
            try
            {
                await probe.Committed.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
                Check(await CountReceiptsAsync(reader, Tenant, Due, token) == 1 &&
                    await jobs.ReadWorkerTimeAsync(token) < abandoned.LeaseUntil && actor.Entries == 0,
                    "the first cleanup page has committed and its reply is held before grant expiry");
                using var progress = CancellationTokenSource.CreateLinkedTokenSource(token);
                progress.CancelAfter(TimeSpan.FromSeconds(12));
                await DriveAsync(async () => (await store.ReadFirstRootAsync(Tenant, reference, progress.Token))
                    is { Status: InstanceStatus.Finished, TerminalRevision: 2, Jobs: null }, progress.Token);
                var outcome = await reader.Database.SqlQuery<Replacement>($"""
                    SELECT "AttemptNumber", "Slot", "Deadline", "EnteredAt", "ReceiptUntil"
                    FROM "elsa_engine_worker_assignment"
                    WHERE "Tenant"={Tenant} AND "Partition"={queued.Job.Partition} AND "Actor"={queued.Job.Actor}
                      AND "Creation"={queued.Job.Creation} AND "Generation"={queued.Job.Generation}
                    """).SingleAsync(token);
                Check(outcome is { AttemptNumber: 2, Slot: null, EnteredAt: not null, ReceiptUntil: not null } &&
                    outcome.Deadline == abandoned.Deadline && outcome.EnteredAt >= abandoned.LeaseUntil &&
                    actor.Entries == 1 && actor.Applications == 1 && !await jobs.TryExpireWorkerGrantAsync(abandoned, token),
                    "the original reservation expires and a replacement applies once using the same job and deadline");
                Check(probe.Deletes == 1 && await CountReceiptsAsync(reader, Tenant, Due, token) == 1 &&
                    !probe.Canceled.Task.IsCompleted && errors.IsEmpty && !loop.IsCompleted,
                    "the cleanup reply is still held and no second page started during expiry and application");
            }
            finally
            {
                stop.Cancel();
                await loop.WaitAsync(token);
            }
            Check(probe.Canceled.Task.IsCompletedSuccessfully && errors.IsEmpty,
                "stop cancels and joins the one held cleanup task");
            await CheckEnteredRecoveryAsync();
            // The held-renewal case has its own budget and starts with a fresh horizon on the same owner.
            using var reportCaseBudget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var ownerEpoch = owner.EpochOf(0);
            var ownerHorizon = reader.Nodes.Where(node => node.Id == owner.Node).Select(node => node.LeaseUntil);
            var previousHorizon = await ownerHorizon.SingleAsync(reportCaseBudget.Token);
            var heartbeat = new NodeHeartbeat(owner.Node, store, [owner], workerOptions.Lease, workerOptions.Lease);
            var beat = await heartbeat.BeatAsync(reportCaseBudget.Token);
            var restoredHorizon = await ownerHorizon.SingleAsync(reportCaseBudget.Token);
            Check(ownerEpoch > 0 && beat is { Owned: [{ Partition: 0, Epoch: var renewedEpoch }] } &&
                renewedEpoch == ownerEpoch && owner.Holds(0) && owner.EpochOf(0) == ownerEpoch &&
                restoredHorizon > previousHorizon && restoredHorizon == beat.Now + (long)workerOptions.Lease.TotalMilliseconds,
                $"the ordinary heartbeat restores the owner horizon at epoch {ownerEpoch} ({previousHorizon} to {restoredHorizon})");
            await CheckReportDuringRenewalAsync(reportCaseBudget.Token);
            Check(owner.Holds(0) && owner.EpochOf(0) == ownerEpoch, "the owner keeps the renewed epoch through application");
            return 0;

            async Task CheckEnteredRecoveryAsync()
            {
                var next = await starts.StartAsync("entered-loss", startSpec, token);
                Check(next is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "a second protected root is admitted");
                var target = next!.Actor!.Value;
                actor.Recovery = target;
                await DriveAsync(async () => (await jobs.ReadQueuedWorkerJobsAsync(new(Tenant, JobPool.Default), 0, null, 24, token)).Jobs.Length == 1, token);
                var job = (await jobs.ReadQueuedWorkerJobsAsync(new(Tenant, JobPool.Default), 0, null, 24, token)).Jobs.Single().Job;
                Task RunAsync(CancellationToken until) =>
                    CheckJobWorkers.For(Tenant, actor, (route, _) => ValueTask.FromResult(route.Queued.Job == job))
                        .RunAsync(store.WorkerJobs, adapter, results.AcceptStagedAsync, 1, owner.Holds,
                            () => until.IsCancellationRequested, errors.Enqueue, TimeSpan.FromMilliseconds(150), until);

                using var first = CancellationTokenSource.CreateLinkedTokenSource(token);
                var running = RunAsync(first.Token);
                string enteredAttempt;
                try { enteredAttempt = await actor.Entered.Task.WaitAsync(token); }
                finally
                {
                    first.Cancel();
                    await running.WaitAsync(token);
                }
                var lost = await ReadAttemptAsync(job, token);
                Check(lost is { AttemptNumber: 1, EnteredAt: not null, Slot: 1, LeaseUntil: not null, ReceiptUntil: null, NoPendingResult: true } &&
                    lost.Attempt == enteredAttempt,
                    "the stopped worker leaves its exact entered attempt and slot without a pending result or receipt");
                Check(lost.LeaseUntil < lost.Deadline,
                    "an entered one-minute job has time to recover after the default worker lease expires");

                using var second = CancellationTokenSource.CreateLinkedTokenSource(token);
                var replacement = RunAsync(second.Token);
                try
                {
                    await DriveAsync(async () => (await store.ReadFirstRootAsync(Tenant, target.Id, token))
                        is { Status: InstanceStatus.Finished, TerminalRevision: 2, Jobs: null }, token);
                    var settled = await ReadAttemptAsync(job, token);
                    Check(settled is { AttemptNumber: 2, Slot: null, ReceiptUntil: not null, NoPendingResult: true } &&
                        settled.Attempt != lost.Attempt && settled.Worker != lost.Worker &&
                        settled.EnteredAt >= lost.LeaseUntil && settled.EnteredAt < lost.Deadline &&
                        settled.Deadline == lost.Deadline && actor.Applications == 2 && errors.IsEmpty,
                        "only the replacement applies, after expiry and before the original deadline");
                }
                finally
                {
                    second.Cancel();
                    await replacement.WaitAsync(token);
                }
            }

            async Task CheckReportDuringRenewalAsync(CancellationToken caseToken)
            {
                var reportRoot = await starts.StartAsync("report-during-renewal", startSpec with
                {
                    Labels = new Dictionary<string, string> { ["executable"] = Kind, ["report-during-renewal"] = "true" }
                }, caseToken);
                Check(reportRoot is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null },
                    "the report-during-renewal root is admitted");
                var reportReference = reportRoot!.Actor!.Value.Id;
                await DriveAsync(async () => (await jobs.ReadQueuedWorkerJobsAsync(new(Tenant, JobPool.Default), 0, null, 24, caseToken)).Jobs
                    is [{ Job.Key: ReportJob }], caseToken);
                var reportJob = (await jobs.ReadQueuedWorkerJobsAsync(new(Tenant, JobPool.Default), 0, null, 24, caseToken)).Jobs.Single().Job;
                var held = new HeldRenewal(store.WorkerJobs, reportJob);
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(caseToken);
                var pickup = CheckJobWorkers.For(Tenant, actor, (route, _) => ValueTask.FromResult(route.Queued.Job.Key is ReportJob or RefillJob));
                var running = pickup.RunAsync(held, adapter, results.AcceptStagedAsync, 1, owner.Holds,
                    () => lifetime.IsCancellationRequested, errors.Enqueue, TimeSpan.FromMilliseconds(150), lifetime.Token);
                try
                {
                    var entered = await actor.ReportEntered.Task.WaitAsync(caseToken);
                    var renewing = await held.Blocked.Task.WaitAsync(caseToken);
                    var live = await ReadAttemptAsync(reportJob, caseToken);
                    var original = held.InitialGrant ?? throw new InvalidOperationException("The initial renewal did not run.");
                    Check(renewing.Attempt == entered && renewing.Attempt == original.Attempt &&
                        renewing.LeaseUntil > original.LeaseUntil && live.Attempt == entered && live.LeaseUntil == renewing.LeaseUntil &&
                        live is { AttemptNumber: 1, EnteredAt: not null, Slot: 1, ReceiptUntil: null, NoPendingResult: true },
                        "the first renewal committed and the second is held before the provider call");

                    // Keep the hold until the original horizon is gone. Staging must use the live durable extension.
                    await DriveAsync(async () => await jobs.ReadWorkerTimeAsync(caseToken) >= original.LeaseUntil, caseToken);
                    using var reportBudget = CancellationTokenSource.CreateLinkedTokenSource(caseToken);
                    reportBudget.CancelAfter(TimeSpan.FromSeconds(4));
                    actor.ReportRelease.SetResult();
                    try
                    {
                        await DriveAsync(async () => (await store.ReadFirstRootAsync(Tenant, reportReference, reportBudget.Token))
                            is { Status: InstanceStatus.Running, State: "report-applied", Revision: 2 }, reportBudget.Token);
                    }
                    catch (OperationCanceledException) when (!caseToken.IsCancellationRequested)
                    {
                        throw new InvalidOperationException("The exact result did not apply while its renewal remained held.");
                    }
                    var applied = await ReadAttemptAsync(reportJob, caseToken);
                    var refill = await actor.RefillEntered.Task.WaitAsync(caseToken);
                    var refilled = await ReadAttemptAsync(reportJob with { Key = RefillJob, Generation = reportJob.Generation + 1 }, caseToken);
                    Check(applied is { AttemptNumber: 1, Slot: null, ReceiptUntil: not null, NoPendingResult: true } &&
                        applied.Attempt == entered && applied.Deadline == original.Deadline && applied.EnteredAt == live.EnteredAt &&
                        refilled is { AttemptNumber: 1, Slot: 1, EnteredAt: not null, ReceiptUntil: null } &&
                        refilled.Attempt == refill && !held.Returned.Task.IsCompleted && held.Attempts == 2 &&
                        actor.ReportApplications == 1 && errors.IsEmpty && owner.Holds(0),
                        "the exact receipt applies once and another job enters the freed slot before renewal returns");

                    held.Release.SetResult();
                    Check(!await held.Returned.Task.WaitAsync(caseToken), "the joined renewal cannot renew the spent attempt");
                    actor.RefillRelease.SetResult();
                    await DriveAsync(async () => (await store.ReadFirstRootAsync(Tenant, reportReference, caseToken))
                        is { Status: InstanceStatus.Finished, TerminalRevision: 3, Jobs: null }, caseToken);
                    Check(held.Attempts == 2 && actor.ReportApplications == 2 && errors.IsEmpty,
                        "both results apply once and no second renewal is left outstanding");
                }
                finally
                {
                    lifetime.Cancel();
                    held.Release.TrySetResult();
                    await running.WaitAsync(caseToken);
                }
            }

            Task<AttemptRow> ReadAttemptAsync(WorkerJobIdentity job, CancellationToken until) => reader.Database.SqlQuery<AttemptRow>($"""
                SELECT "AttemptNumber", "Attempt", "Worker", "Slot", "Deadline", "EnteredAt", "LeaseUntil", "ReceiptUntil",
                    "PendingResult" IS NULL AS "NoPendingResult"
                FROM "elsa_engine_worker_assignment"
                WHERE "Tenant"={Tenant} AND "Partition"={job.Partition} AND "Actor"={job.Actor}
                  AND "Creation"={job.Creation} AND "Generation"={job.Generation}
                """).SingleAsync(until);

            async Task DriveAsync(Func<Task<bool>> observed, CancellationToken until)
            {
                while (!await observed())
                {
                    await owner.WokenAsync(null, until);
                    await owner.RunAsync(until);
                    await Task.Delay(20, until);
                }
            }
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static ValueTask<bool> Protect(PendingRootStart pending, CancellationToken _) =>
        ValueTask.FromResult(pending.Type == Kind && PendingRootStart.OwnsIssuance(pending.Issuance));

    private static async Task SeedReceiptsAsync(EngineDb db, string tenant, string prefix, long cutoff, int count, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        engine.AddRange(Enumerable.Range(1, count).Select(number => new WorkerAssignmentEntity
        {
            Tenant = tenant, Actor = prefix + number, Creation = 1, JobKey = "\"work\"", Deadline = 4_000_000, OriginActor = prefix + number,
            OriginCreation = 1, Worker = "worker", Attempt = "receipt-" + number, AttemptNumber = 1, EnteredAt = 1, ReceiptUntil = cutoff,
            ReceiptResult = new byte[32]
        }));
        await engine.SaveChangesAsync(token);
    }

    private static Task<long> CountReceiptsAsync(EngineDb db, string tenant, long cutoff, CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT COUNT(*) AS "Value" FROM "elsa_engine_worker_assignment" WHERE "Tenant"={tenant} AND "ReceiptUntil"={cutoff}
            """).SingleAsync(token);

    private sealed record AttemptRow(int AttemptNumber, string Attempt, string Worker, int? Slot, long Deadline, long? EnteredAt,
        long? LeaseUntil, long? ReceiptUntil, bool NoPendingResult);

    private sealed record Replacement(int AttemptNumber, int? Slot, long Deadline, long? EnteredAt, long? ReceiptUntil);

    private sealed class HeldCleanup : DbTransactionInterceptor
    {
        private int _armed;
        private int _deletes;
        private DbTransaction? _first;
        internal readonly TaskCompletionSource Committed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal DbCommandInterceptor Commands => new DeleteProbe(this);
        internal int Deletes => Volatile.Read(ref _deletes);
        internal string? ClockToPin { get; set; }
        internal IReadOnlyList<string>? Plan { get; private set; }
        internal void Arm() => Volatile.Write(ref _armed, 1);

        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (!ReferenceEquals(transaction, Interlocked.CompareExchange(ref _first, null, transaction))) return;
            Committed.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { Canceled.TrySetResult(); throw; }
        }

        private sealed class DeleteProbe(HeldCleanup hold) : DbCommandInterceptor
        {
            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (!IsReceiptSweep(command, eventData)) return result;
                if (hold.ClockToPin is { } clock)
                    command.CommandText = command.CommandText.Replace(clock, Due.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                if (hold.Plan is not null || command is not SqliteCommand && !ServerDatabase.IsMySql) return result;

                await using var explain = command.Connection!.CreateCommand();
                explain.Transaction = command.Transaction;
                explain.CommandText = (command is SqliteCommand ? "EXPLAIN QUERY PLAN " : "EXPLAIN ") + command.CommandText;
                foreach (DbParameter parameter in command.Parameters)
                {
                    var copy = explain.CreateParameter();
                    copy.ParameterName = parameter.ParameterName;
                    copy.DbType = parameter.DbType;
                    copy.Value = parameter.Value;
                    explain.Parameters.Add(copy);
                }
                var plan = new List<string>();
                await using var reader = await explain.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    plan.Add(command is SqliteCommand ? reader.GetString(3) : $"{reader["type"]} {reader["key"]}");
                hold.Plan = plan;
                return result;
            }

            public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
                int result, CancellationToken cancellationToken = default)
            {
                if (Volatile.Read(ref hold._armed) != 0 && IsReceiptSweep(command, eventData))
                {
                    if (Interlocked.Increment(ref hold._deletes) == 1) Volatile.Write(ref hold._first, command.Transaction);
                }
                return ValueTask.FromResult(result);
            }

            // The EF delete when an actor finishes also mentions ReceiptUntil (IS NULL).
            private static bool IsReceiptSweep(DbCommand command, CommandEventData data) =>
                data.CommandSource == CommandSource.ExecuteSqlRaw && command.CommandText.StartsWith("DELETE ", StringComparison.Ordinal) &&
                command.CommandText.Contains("elsa_engine_worker_assignment", StringComparison.Ordinal) &&
                command.CommandText.Contains("ReceiptUntil", StringComparison.Ordinal);
        }
    }

    private sealed class HeldRenewal(IWorkerJobStore inner, WorkerJobIdentity observed) : IWorkerJobStore
    {
        public Task<WorkerJobCount> CountWorkerJobsAsync(JobQueue queue, int limit, int? jobsPerWorkflow, CancellationToken token) =>
            inner.CountWorkerJobsAsync(queue, limit, jobsPerWorkflow, token);

        private int _attempts;
        internal int Attempts => Volatile.Read(ref _attempts);
        internal WorkerJobGrant? InitialGrant { get; private set; }
        internal TaskCompletionSource<WorkerJobGrant> Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<WorkerJobGrant?> TryRenewWorkerGrantAsync(WorkerJobGrant grant, TimeSpan lease, CancellationToken token)
        {
            if (grant.Job != observed) return await inner.TryRenewWorkerGrantAsync(grant, lease, token);
            var ordinal = Interlocked.Increment(ref _attempts);
            if (ordinal == 1) InitialGrant = grant;
            if (ordinal != 2) return await inner.TryRenewWorkerGrantAsync(grant, lease, token);

            Blocked.SetResult(grant);
            await Release.Task.WaitAsync(token);
            var renewed = await inner.TryRenewWorkerGrantAsync(grant, lease, token);
            Returned.SetResult(renewed is not null);
            return renewed;
        }

        public FoundationSelfIssuer? WorkerIssuer => inner.WorkerIssuer;
        public Task<int> SweepWorkerReceiptsAsync(string tenant, int limit, CancellationToken token) =>
            inner.SweepWorkerReceiptsAsync(tenant, limit, token);
        public Task<int[]> ReadWorkerScopesAsync(string tenant, int[] scopes, WorkerScan scan, CancellationToken token) =>
            inner.ReadWorkerScopesAsync(tenant, scopes, scan, token);
        public Task<QueuedWorkerJobPage> ReadQueuedWorkerJobsAsync(JobQueue queue, int partition, WorkerJobIdentity? after, int limit,
            CancellationToken token) => inner.ReadQueuedWorkerJobsAsync(queue, partition, after, limit, token);
        public Task<QueuedWorkerDispatch?> ReadQueuedWorkerDispatchAsync(QueuedWorkerJob candidate, string? scheduleType, CancellationToken token) =>
            inner.ReadQueuedWorkerDispatchAsync(candidate, scheduleType, token);
        public Task<WorkerJobGrant?> TryGrantDispatchedWorkerJobAsync(QueuedWorkerDispatch dispatch, string worker, int limit,
            TimeSpan lease, CancellationToken token) => inner.TryGrantDispatchedWorkerJobAsync(dispatch, worker, limit, lease, token);
        public ValueTask<long> ReadWorkerTimeAsync(CancellationToken token) => inner.ReadWorkerTimeAsync(token);
        public Task<WorkerCallbackBinding?> ReadWorkerBindingAsync(WorkerJobGrant grant, CancellationToken token,
            WorkerCallbackBinding? deniedBinding = null, string? expectedPayload = null) =>
            inner.ReadWorkerBindingAsync(grant, token, deniedBinding, expectedPayload);
        public Task<WorkerEntryResult> TryEnterAsync(WorkerJobGrant grant, WorkerCallbackBinding expected, string? expectedPayload,
            CancellationToken token) => inner.TryEnterAsync(grant, expected, expectedPayload, token);
        public Task<StageWorkerCompletion> StageWorkerCompletionAsync(WorkerJobGrant grant, JobFinished outcome, CancellationToken token) =>
            inner.StageWorkerCompletionAsync(grant, outcome, token);
        public Task<StagedWorkerCompletionPage> ReadStagedWorkerCompletionsAsync(string tenant, int partition,
            WorkerJobIdentity? after, int limit, CancellationToken token) =>
            inner.ReadStagedWorkerCompletionsAsync(tenant, partition, after, limit, token);
        public Task<ExpiredWorkerGrantPage> ReadExpiredWorkerGrantsAsync(string tenant, int partition, ActiveWorkerCursor? after,
            int limit, CancellationToken token) => inner.ReadExpiredWorkerGrantsAsync(tenant, partition, after, limit, token);
        public Task<bool> TryExpireWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) => inner.TryExpireWorkerGrantAsync(grant, token);
        public Task<bool> TryReleaseWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) => inner.TryReleaseWorkerGrantAsync(grant, token);
        public Task<QueuedWorkerDispatch?> ReadOfferedWorkerDispatchAsync(OfferedWorkerJob offer, string? scheduleType, CancellationToken token) =>
            inner.ReadOfferedWorkerDispatchAsync(offer, scheduleType, token);
        public Task<WorkerJobGrant?> TryTakeOfferedWorkerJobAsync(OfferedWorkerJob offer, string worker, TimeSpan lease, CancellationToken token) =>
            inner.TryTakeOfferedWorkerJobAsync(offer, worker, lease, token);

        public Task<bool> TryReturnOfferedWorkerJobAsync(OfferedWorkerJob offer, CancellationToken token) =>
            inner.TryReturnOfferedWorkerJobAsync(offer, token);
        public Task<RetryWorkerJob> TryRetryWorkerJobAsync(WorkerJobGrant grant, TimeSpan delay, CancellationToken token) =>
            inner.TryRetryWorkerJobAsync(grant, delay, token);
    }

    private sealed class ProbeActor : ActorCore.IActorType
    {
        internal ActorCore.ActorRef? Recovery { get; set; }
        internal TaskCompletionSource<string> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<string> ReportEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<string> RefillEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReportRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource RefillRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int ReportApplications { get; private set; }
        private int _entries;
        private int _applications;
        internal int Entries => Volatile.Read(ref _entries);
        internal int Applications => Volatile.Read(ref _applications);
        public string Type => Kind;
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);

        public async ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token)
        {
            if (job.Key is ReportJob or RefillJob)
            {
                Check(job.AttemptNumber == 1, "the report fixture never re-enters a job");
                var (entered, release) = job.Key == ReportJob ? (ReportEntered, ReportRelease) : (RefillEntered, RefillRelease);
                entered.SetResult(job.AttemptId);
                await release.Task.WaitAsync(token);
                return job.Key;
            }
            if (job.Actor == Recovery && job.AttemptNumber == 1)
            {
                Entered.SetResult(job.AttemptId);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            Check(job.Key == JobKey && job.AttemptNumber == 2 &&
                Interlocked.Increment(ref _entries) == (job.Actor == Recovery ? 2 : 1), "one replacement callback enters");
            return JobKey;
        }

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken token)
        {
            foreach (var input in turn.Inbox)
                if (input.Kind == ActorCore.Kinds.Start)
                {
                    turn.State = "waiting";
                    if (turn.Header.Labels.ContainsKey("report-during-renewal"))
                        turn.StartJob(ReportJob, null, TimeSpan.FromMinutes(1));
                    else
                        turn.StartJob(JobKey, null, Recovery is null ? TimeSpan.FromSeconds(35) : TimeSpan.FromMinutes(1));
                }
                else if (input is { Kind: ActorCore.Kinds.JobFinished, Payload: { } payload })
                {
                    var result = Json.Read<ActorCore.JobFinished>(payload);
                    if (result is { Key: ReportJob, Error: null })
                    {
                        Check(++ReportApplications == 1, "the held-renewal result applies once");
                        turn.State = "report-applied";
                        turn.StartJob(RefillJob, null, TimeSpan.FromMinutes(1));
                        continue;
                    }
                    if (result is { Key: RefillJob, Error: null })
                        Check(++ReportApplications == 2, "the refill result applies once");
                    else
                        Check(result is { Key: JobKey, Error: null } &&
                            Interlocked.Increment(ref _applications) == (Recovery is null ? 1 : 2), "one successful replacement result applies");
                    turn.End(ActorCore.ActorStatus.Finished);
                }
            return ValueTask.CompletedTask;
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("ok " + message);
    }
}
