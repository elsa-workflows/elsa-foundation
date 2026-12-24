using System.Collections.Concurrent;
using System.Data.Common;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Kernel.Runtime;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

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

    internal static async Task<int> RunAsync(bool postgres, bool inBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("worker-receipt-cleanup-");
        try
        {
            var path = directory is null ? null : Path.Combine(directory.FullName, "receipts.db");
            var probe = new HeldCleanup();
            var options = new DbContextOptionsBuilder<KernelDb>().AddInterceptors(probe.Commands, probe);
            if (postgres)
                options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
                    throw new InvalidOperationException("Set a fresh private PostgreSQL database."));
            else
                options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path!, ForeignKeys = true, Pooling = false }.ToString());
            var definitions = new SqliteAdmissionDefinitions();
            var eventHost = new RootPublicEventHost(Kind, true);
            var format = StoreFormat.RootWorkerPickupQualification;
            KernelDb Open() => postgres ? KernelDb.ForPostgresWorkerPickupQualification(options.Options, eventHost)
                : KernelDb.ForSqliteRootRuntime(options.Options, definitions, format, eventHost);
            var store = new EfStore(Open, postgres, inBatch) { CommitSql = CommitSql.Owned };
            IWorkerJobStore jobs = store;

            await using (var db = Open())
            {
                if (postgres)
                {
                    Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "PostgreSQL starts empty");
                    await store.CreateAsync(1);
                    await store.InstallPreviewRootSchemaAsync(token);
                }
                else await ProductStore.InstallSqliteAsync(db, 1, token);

                await SeedReceiptsAsync(db, Tenant, "due", Due, 65, token);
                await SeedReceiptsAsync(db, OtherTenant, "due", Due, 1, token);
                await SeedReceiptsAsync(db, Tenant, "future", Future, 1, token);
                await CheckIndexGuardsAsync(db, jobs, postgres, token);
                if (postgres) await CheckPostgresStartupIndexGuardsAsync(Open, db, token);
                Check(await jobs.SweepWorkerReceiptsAsync(Tenant, 64, token) == 64 &&
                    await CountReceiptsAsync(db, Tenant, Due, token) == 1, "one cleanup call removes at most one page");
                if (!postgres)
                {
                    var plan = probe.SqlitePlan ?? [];
                    Check(plan.Any(line => line.Contains("USING INTEGER PRIMARY KEY (rowid=?)", StringComparison.Ordinal)) &&
                        plan.Count(line => line.Contains("IX_FoundationWorkerAssignments_ReceiptDue", StringComparison.Ordinal)) == 1,
                        $"SQLite deletes by rowid and uses the receipt expiry index only to select the page ({string.Join(" | ", plan)})");
                }
                Check(await jobs.SweepWorkerReceiptsAsync(Tenant, 64, token) == 1 &&
                    await jobs.SweepWorkerReceiptsAsync(Tenant, 64, token) == 0 &&
                    await CountReceiptsAsync(db, Tenant, Due, token) == 0 &&
                    await CountReceiptsAsync(db, OtherTenant, Due, token) == 1 &&
                    await CountReceiptsAsync(db, Tenant, Future, token) == 1,
                    "the last page drains exactly once and preserves a live receipt and the same key in another tenant");
            }

            await store.EnableRootSelfSendsAsync(token);
            await store.EnableRootJobsAsync(token);
            await store.EnableRootChildrenAsync(token);
            var actor = new ProbeActor();
            var roots = postgres ? store.BindWorkerNode(actor.Withholds) : store.BindSqliteWorkerNode(actor.Withholds);
            var adapter = new ActorAdapter(store.WorkerHeaders(roots), actor, store.RootSelfIssuer,
                rootJobHandle: store.RootJobHandle, rootTimedJobClock: store.ReadRootTimedJobPublicationTimeAsync);
            var workerOptions = new WorkerOptions { Partitions = 1, Lease = TimeSpan.FromSeconds(40) };
            await using var owner = Worker.ForNode("receipt-owner", store, adapter, workerOptions);
            await owner.GainSetAsync([0], token);
            Check(owner.Holds(0), "the owner has the physical partition");

            var scope = Elsa.ActorFoundation.TestSupport.ContractScopes.Bind(Tenant);
            var starts = postgres
                ? PostgresPreviewHosting.CreateRequestsWithRootStartProtection(Open, "receipt-owner", Kind, Protect)
                    .BindProtectedRootStarts(scope)
                : SqliteEmbeddedHosting.CreateRequests(path!, "receipt-owner", Kind, qualificationFormat: format, protectRootStart: Protect)
                    .BindProtectedRootStarts(scope);
            var startSpec = new Contract.StartSpec(Kind, "initial", Labels: new Dictionary<string, string> { ["executable"] = Kind });
            var admission = await starts.StartAsync("receipt-expiry", startSpec, token);
            Check(admission is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "the root is admitted by the protected start path");
            var reference = admission!.Actor!.Value.Id;
            await DriveAsync(async () => (await jobs.ReadQueuedWorkerJobsAsync(Tenant, 0, null, 24, token)).Jobs.Length == 1, token);
            var queued = (await jobs.ReadQueuedWorkerJobsAsync(Tenant, 0, null, 24, token)).Jobs.Single();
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
            var loop = pickup.RunAsync(jobs, adapter, results.AcceptStagedAsync, 1, owner.Holds,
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
                    FROM "FoundationWorkerAssignments"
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
                await DriveAsync(async () => (await jobs.ReadQueuedWorkerJobsAsync(Tenant, 0, null, 24, token)).Jobs.Length == 1, token);
                var job = (await jobs.ReadQueuedWorkerJobsAsync(Tenant, 0, null, 24, token)).Jobs.Single().Job;
                Task RunAsync(CancellationToken until) =>
                    CheckJobWorkers.For(Tenant, actor, (route, _) => ValueTask.FromResult(route.Queued.Job == job))
                        .RunAsync(jobs, adapter, results.AcceptStagedAsync, 1, owner.Holds,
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
                await DriveAsync(async () => (await jobs.ReadQueuedWorkerJobsAsync(Tenant, 0, null, 24, caseToken)).Jobs
                    is [{ Job.Key: ReportJob }], caseToken);
                var reportJob = (await jobs.ReadQueuedWorkerJobsAsync(Tenant, 0, null, 24, caseToken)).Jobs.Single().Job;
                var held = new HeldRenewal(jobs, reportJob);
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
                FROM "FoundationWorkerAssignments"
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

    private static Task SeedReceiptsAsync(KernelDb db, string tenant, string prefix, long cutoff, int count,
        CancellationToken token) => db.Database.ExecuteSqlInterpolatedAsync($"""
        WITH RECURSIVE seq(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM seq WHERE n<{count})
        INSERT INTO "FoundationWorkerAssignments" ("Tenant","Partition","Actor","Creation","Generation","JobKey","Deadline",
            "OriginPartition","OriginActor","OriginCreation","Slot","Worker","Attempt","LeaseUntil","AttemptNumber",
            "EnteredAt","ReceiptUntil","ReceiptResult","PendingResult")
        SELECT {tenant},0,{prefix}||n,1,0,'"work"',4000000,0,{prefix}||n,1,NULL,'worker','receipt-'||n,NULL,1,1,{cutoff},{new byte[32]},NULL
        FROM seq
        """, token);

    private static Task<long> CountReceiptsAsync(KernelDb db, string tenant, long cutoff, CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT COUNT(*) AS "Value" FROM "FoundationWorkerAssignments" WHERE "Tenant"={tenant} AND "ReceiptUntil"={cutoff}
            """).SingleAsync(token);

    private static async Task CheckIndexGuardsAsync(KernelDb db, IWorkerJobStore jobs, bool postgres, CancellationToken token)
    {
        // These are fixed DDL alternatives in a fresh test database. A matching name is insufficient.
        string[] variants =
        [
            """ "Tenant", "Actor" """,
            """ "Tenant", "ReceiptUntil" DESC """,
            postgres ? """ "Tenant" COLLATE "default", "ReceiptUntil" """ : """ "Tenant" COLLATE NOCASE, "ReceiptUntil" """
        ];
        if (postgres) variants = [..variants, """ "Tenant" text_pattern_ops, "ReceiptUntil" """];
        var installedSql = postgres
            ? """CREATE INDEX "IX_FoundationWorkerAssignments_ReceiptDue" ON "FoundationWorkerAssignments" ("Tenant", "ReceiptUntil") WHERE "ReceiptUntil" IS NOT NULL"""
            : await db.Database.SqlQueryRaw<string>("""
                SELECT sql AS "Value" FROM sqlite_schema WHERE name='IX_FoundationWorkerAssignments_ReceiptDue'
                """).SingleAsync(token);
        foreach (var columns in variants)
        {
            await ReplaceIndexAsync($"""
                CREATE INDEX "IX_FoundationWorkerAssignments_ReceiptDue" ON "FoundationWorkerAssignments" ({columns})
                    WHERE "ReceiptUntil" IS NOT NULL
                """);
            var refused = false;
            try { await jobs.SweepWorkerReceiptsAsync(Tenant, 64, token); }
            catch (StoreFormatException) { refused = true; }
            Check(refused && await CountReceiptsAsync(db, Tenant, Due, token) == 65,
                $"cleanup refuses the invalid index before deleting receipts ({columns.Trim()})");
        }
        await ReplaceIndexAsync(installedSql);

        Task ReplaceIndexAsync(string create) => db.Database.ExecuteSqlRawAsync(
            """DROP INDEX "IX_FoundationWorkerAssignments_ReceiptDue";""" + create, token);
    }

    private static async Task CheckPostgresStartupIndexGuardsAsync(Func<KernelDb> open, KernelDb db, CancellationToken token)
    {
        (string Name, string Shape)[] indexes =
        [
            ("IX_FoundationWorkerAssignments_OriginSlot",
                """("Tenant", "OriginPartition", "OriginActor", "OriginCreation", "Slot") WHERE "Slot" IS NOT NULL"""),
            ("IX_FoundationWorkerAssignments_Queued",
                """("Tenant", "Partition", "Actor", "Creation", "Generation") WHERE "Slot" IS NULL"""),
            ("IX_FoundationWorkerAssignments_ReceiptDue",
                """("Tenant", "ReceiptUntil" DESC) WHERE "ReceiptUntil" IS NOT NULL""")
        ];

        const string node = "receipt-startup";
        var requests = PostgresPreviewHosting.CreateRequestsWithRootStartProtection(open, node, Kind, Protect);
        await PostgresPreviewHosting.OpenFoundationAsync(open, Kind, requests, cancellationToken: token);
        foreach (var (name, shape) in indexes)
        {
            // Fixed alternatives on the disposable qualification database. The slot replacement is deliberately non-unique.
            var index = $"""
                "{name}"
                """;
            var original = await ReadDefinitionAsync();
            await db.Database.ExecuteSqlRawAsync($"""
                DROP INDEX {index};
                CREATE INDEX {index} ON "FoundationWorkerAssignments" {shape};
                """, token);
            try
            {
                var altered = await ReadDefinitionAsync();
                Check(original != altered, $"{name} keeps its name with a different definition");
                await RequireRefusalAsync(async () => { _ = await EfStore.VerifyInstalledShippedRootAsync(db, token); }, "cold install");
                await RequireRefusalAsync(() => PostgresPreviewHosting.OpenFoundationAsync(open, Kind, requests, cancellationToken: token),
                    "standalone ingress");
                await using var hosted = new PostgresPreviewHostedService(open, node, new ProbeActor(),
                    message => throw new InvalidOperationException(message), requests: requests)
                {
                    JobWorkers = CheckJobWorkers.For(Tenant, new ProbeActor(), (_, _) => ValueTask.FromResult(false))
                };
                await RequireRefusalAsync(() => hosted.StartAsync(token), "host startup");
                Check(await ReadDefinitionAsync() == altered && !await db.Nodes.AnyAsync(token) &&
                    !await db.Partitions.AnyAsync(partition => partition.Owner != null || partition.Epoch != 0, token),
                    $"{name} is left unrepaired and no node or owner has started");
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync($"DROP INDEX {index};" + original, token);
            }

            Task<string> ReadDefinitionAsync() => db.Database.SqlQuery<string>($"""
                SELECT pg_catalog.pg_get_indexdef(pg_catalog.to_regclass({index})) AS "Value"
                """).SingleAsync(token);

            async Task RequireRefusalAsync(Func<Task> start, string phase)
            {
                try { await start(); }
                catch (StoreFormatException error) when (error.Message.Contains(name, StringComparison.Ordinal))
                {
                    Check(true, $"{phase} refuses the altered {name}");
                    return;
                }
                Check(false, $"{phase} refuses the altered {name}");
            }
        }
    }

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
        internal IReadOnlyList<string>? SqlitePlan { get; private set; }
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
                if (command is not SqliteCommand || hold.SqlitePlan is not null || !IsReceiptSweep(command)) return result;

                await using var explain = command.Connection!.CreateCommand();
                explain.Transaction = command.Transaction;
                explain.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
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
                while (await reader.ReadAsync(cancellationToken)) plan.Add(reader.GetString(3));
                hold.SqlitePlan = plan;
                return result;
            }

            public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
                int result, CancellationToken cancellationToken = default)
            {
                if (Volatile.Read(ref hold._armed) != 0 && IsReceiptSweep(command))
                {
                    if (Interlocked.Increment(ref hold._deletes) == 1) Volatile.Write(ref hold._first, command.Transaction);
                }
                return ValueTask.FromResult(result);
            }

            private static bool IsReceiptSweep(DbCommand command) =>
                command.CommandText.Contains("DELETE FROM \"FoundationWorkerAssignments\"", StringComparison.Ordinal) &&
                command.CommandText.Contains("ORDER BY \"ReceiptUntil\" LIMIT", StringComparison.Ordinal);
        }
    }

    private sealed class HeldRenewal(IWorkerJobStore inner, WorkerJobIdentity observed) : IWorkerJobStore
    {
        public Task<WorkerJobCount> CountWorkerJobsAsync(string tenant, int limit, CancellationToken token) =>
            inner.CountWorkerJobsAsync(tenant, limit, token);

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

        public bool SupportsWorkerScopeHints => inner.SupportsWorkerScopeHints;
        public FoundationSelfIssuer? WorkerIssuer => inner.WorkerIssuer;
        public Task<int> SweepWorkerReceiptsAsync(string tenant, int limit, CancellationToken token) =>
            inner.SweepWorkerReceiptsAsync(tenant, limit, token);
        public Task<int[]> ReadWorkerScopesAsync(string tenant, int[] scopes, WorkerScan scan, CancellationToken token) =>
            inner.ReadWorkerScopesAsync(tenant, scopes, scan, token);
        public Task<QueuedWorkerJobPage> ReadQueuedWorkerJobsAsync(string tenant, int partition, WorkerJobIdentity? after, int limit,
            CancellationToken token) => inner.ReadQueuedWorkerJobsAsync(tenant, partition, after, limit, token);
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
    }

    private sealed class ProbeActor : Contract.IActorType
    {
        internal Contract.ActorRef? Recovery { get; set; }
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
        public bool Withholds(Contract.ActorHeader header) => false;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => new([], [], []);

        public async ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token)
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

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            foreach (var input in turn.Inbox)
                if (input.Kind == Contract.Kinds.Start)
                {
                    turn.State = "waiting";
                    if (turn.Header.Labels.ContainsKey("report-during-renewal"))
                        turn.StartJob(ReportJob, null, TimeSpan.FromMinutes(1));
                    else
                        turn.StartJob(JobKey, null, Recovery is null ? TimeSpan.FromSeconds(35) : TimeSpan.FromMinutes(1));
                }
                else if (input is { Kind: Contract.Kinds.JobFinished, Payload: { } payload })
                {
                    var result = Json.Read<Contract.JobFinished>(payload);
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
                    turn.End(Contract.ActorStatus.Finished);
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
