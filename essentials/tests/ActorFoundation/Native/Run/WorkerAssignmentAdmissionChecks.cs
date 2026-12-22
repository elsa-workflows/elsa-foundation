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
using ResultDisposition = Kernel.EntityFramework.EfStore.WorkerResultDisposition;
using Origin = Kernel.EntityFramework.EfStore.WorkerJobOrigin;

namespace Kernel.Native.Run;

internal static class WorkerAssignmentAdmissionChecks
{
    private const string Kind = "assigned-work-fixture";
    private const string Tenant = "worker-assignment";
    private const string JobKey = "fixture-job";
    private const string DeadlineFixture = "running-deadline";
    private const string LaterDeadlineFixture = "running-later-job-deadline";
    private const string SiblingJob = "sibling-job";
    private const string QueuedJob = "queued-job";
    private const string Injected = "Rollback the assigned-work fixture transaction.";

    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = budget.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("worker-assignment-");
        try
        {
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres) options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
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
            await RequireIncompatibleRefusalAsync();
            var pg = new PostgresRootAdmission(Open, TimeSpan.FromMinutes(1));
            var sqlite = new SqliteRootAdmission(Open, TimeSpan.FromMinutes(1), definitions);
            var bound = EmbeddedTenant.Bind(Tenant);
            var rollback = await StartAsync("atomic-birth", "waiting");
            var expectedRollback = false;
            Exception? commitError = null;
            (Grant Grant, Contract.ActorRef Target)? abortRetirement = null;
            (Identity Job, Func<Task> CheckRollback)? abortDeadline = null;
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
                if (abortRetirement is { } stop && batch.Turns.Any(turn => turn.FoundationRootOperator?.Kind == Kinds.Terminate))
                {
                    observe.AbortRemoval = true;
                    try
                    {
                        await store.CommitAsync(batch, ct);
                        throw new InvalidOperationException("Expected terminal checkpoint and slot removal rollback.");
                    }
                    catch (Exception error) when (!observe.AbortRemoval && error.ToString().Contains(Injected, StringComparison.Ordinal))
                    {
                        var restored = (await ReadAssignmentsAsync()).Single(job => job.Actor == stop.Grant.Job.Actor);
                        Check(restored.Slot == stop.Grant.Slot && restored.Attempt == stop.Grant.Attempt &&
                            await store.ReadFirstRootAsync(Tenant, stop.Target.Id, ct) is { Status: InstanceStatus.Running, Revision: 1, Jobs: not null } &&
                            (await TimedRowsAsync(stop.Grant)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                            "rollback preserves the same active grant, pending job and deadline, and running workflow checkpoint");
                        abortRetirement = null;
                    }
                }
                if (abortDeadline is { } stopTimeout && batch.Turns.Any(turn => turn.Instance == stopTimeout.Job.Actor &&
                    turn.Consumed.Count == 2 && turn.Sent is [{ Kind: Kinds.JobFinished }]))
                {
                    txProbe.AbortCommit = true;
                    try
                    {
                        await store.CommitAsync(batch, ct);
                        throw new InvalidOperationException("Expected the deadline conversion to roll back.");
                    }
                    catch (Exception error) when (!txProbe.AbortCommit && error.ToString().Contains(Injected, StringComparison.Ordinal))
                    {
                        await stopTimeout.CheckRollback();
                        abortDeadline = null;
                    }
                }
                return await store.CommitAsync(batch, ct);
            }

            Grant firstGrant;
            long firstEntry;
            PartitionFence firstFence;
            await using (var owner = await TakeAsync(store, proxy, "original"))
            {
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
                await VerifyTerminationAsync(owner, entered: false);
                await VerifyTerminationAsync(owner, entered: true);
                await VerifyRunningDeadlinesAsync(owner);
                if (postgres)
                {
                    await VerifySuspendedExpiryAsync(owner, entered: false);
                    await VerifySuspendedExpiryAsync(owner, entered: true);
                }
                Check(actor.Entries == 0, "the workflow owner never starts a qualification job through the legacy local driver");
                firstFence = owner.Fences.Single();
            }

            var replacementStore = Store();
            var successorProxy = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
            var successorControl = (PostgresRootParkOpeningChecks.ObservedCommit)(object)successorProxy;
            successorControl.Store = replacementStore;
            successorControl.Write = async (batch, ct) =>
            {
                try
                {
                    var result = await replacementStore.CommitAsync(batch, ct);
                    if (!result.Landed) Console.WriteLine($"replacement commit refused: turns={batch.Turns.Count} seen={batch.Seen.Count} trials={batch.Trial.Count}");
                    return result;
                }
                catch (Exception error) { commitError = error; throw; }
            };
            await using (var replacement = await TakeAsync(replacementStore, successorProxy, "replacement"))
            {
                var row = (await ReadAssignmentsAsync()).Single(job => job.Actor == firstGrant.Job.Actor);
                Check(replacement.EpochOf(0) > firstFence.Epoch && row.Attempt == firstGrant.Attempt && row.Worker == firstGrant.Worker &&
                    row.Slot == firstGrant.Slot && row.LeaseUntil == firstGrant.LeaseUntil && row.Deadline == firstGrant.Deadline &&
                    row.AttemptNumber == 1 && row.EnteredAt == firstEntry &&
                    await replacementStore.TryEnterWorkerJobAsync(firstGrant, token) is null,
                    "owner transfer preserves the worker assignment, single entry and admitted deadline");
                Check(await replacementStore.TryGrantWorkerJobAsync(firstGrant.Job with { Creation = firstGrant.Job.Creation + 1 },
                    "wrong-incarnation", 2, TimeSpan.FromMinutes(1), token) is null,
                    "a different creation at the same physical address cannot borrow the assignment");
                var (expired, nextGrant) = await ReplaceExpiredAttemptAsync(replacementStore);
                await VerifySettlementAsync(replacement, replacementStore, firstGrant, firstFence, expired, nextGrant);
            }
            await RequireIncompatibleRefusalAsync();
            return 0;

            async Task RequireIncompatibleRefusalAsync()
            {
                foreach (var prior in new[] { StoreFormat.RootFailedDeliveryRecovery, StoreFormat.RootParkedTimedJobsQualification })
                {
                    KernelDb OpenPrior() => postgres ? prior == StoreFormat.RootFailedDeliveryRecovery
                            ? KernelDb.ForPostgresRootShipped(options.Options, eventHost)
                            : KernelDb.ForPostgresParkedTimedJobsQualification(options.Options, eventHost)
                        : KernelDb.ForSqliteRootRuntime(options.Options, definitions, prior, eventHost);
                    var before = await CountsAsync();
                    var reader = new EfStore(OpenPrior, postgres, fenceInBatch);
                    await RequireFormatRefusalAsync(() => reader.ReadFirstRootAsync(Tenant, "no-such-reference", token));
                    await RequireFormatRefusalAsync(async () =>
                    {
                        var spec = new StartSpec(Kind, "waiting");
                        if (postgres) return (await new PostgresRootAdmission(OpenPrior, TimeSpan.Zero).AdmitAsync(Tenant, "old-write", spec, cancellationToken: token)).Reference;
                        return (await new SqliteRootAdmission(OpenPrior, TimeSpan.Zero, definitions).StartAsync(Tenant, "old-write", spec, null, null, token)).Actor?.Id;
                    });
                    Check(await CountsAsync() == before, "incompatible readers and writers refuse the assignment profile before admitting work");
                }

                async Task<AdmissionCounts> CountsAsync()
                {
                    await using var db = Open();
                    return await db.Database.SqlQueryRaw<AdmissionCounts>("""
                        SELECT (SELECT COUNT(*) FROM "FoundationWorkerAssignments") AS "Jobs",
                            (SELECT COUNT(*) FROM "FoundationRootBirths") AS "Births", (SELECT COUNT(*) FROM "Messages") AS "Messages"
                        """).SingleAsync(token);
                }

                static async Task RequireFormatRefusalAsync<T>(Func<Task<T>> use)
                {
                    try { await use(); }
                    catch (StoreFormatException) { return; }
                    throw new InvalidOperationException("An incompatible provider operation passed its store format gate.");
                }
            }

            async Task VerifyTerminationAsync(Worker owner, bool entered)
            {
                var name = entered ? "after-entry" : "before-entry";
                var jobs = await CreateRetiredOriginAsync(owner, name);
                var ended = await AssignAsync(jobs[0], "job-a") ?? throw new InvalidOperationException("Missing grant A.");
                var sibling = await AssignAsync(jobs[1], "job-b") ?? throw new InvalidOperationException("Missing grant B.");
                if (entered) Check(await store.TryEnterWorkerJobAsync(ended, token) is not null, "A holds its own worker entry before termination");
                Check(await store.TryEnterWorkerJobAsync(sibling, token) is not null && await AssignAsync(jobs[2], "job-c") is null,
                    "the entered sibling keeps one slot and the third job stays queued at the cap");
                var target = new Contract.ActorRef(await PhysicalReferenceAsync(ended));
                await using var cursorDb = Open();
                var cursor = postgres ? await pg.OpenJournalCursorAsync(token)
                    : await SqliteRootAdmission.ReadSelectionCursorAsync(cursorDb, token);
                var selection = PostgresRootSelection.SealRunning(cursor, Tenant, target.Id);
                var admitted = postgres
                    ? await new PostgresRootIngress(pg, Kind, (_, _) => true, (_, _) => true).SendAsync(bound, new Contract.Target.Ref(target),
                        "terminate-" + name, Contract.Kinds.Terminate, Json.Write(new Contract.OperatorCommand(selection)), cancellationToken: token)
                    : await sqlite.OperateAsync(Tenant, target, "terminate-" + name, Contract.Kinds.Terminate, selection, null, null, token);
                Check(admitted.Outcome == Contract.AdmissionOutcome.Accepted, "the operator admits Terminate for this exact actor");
                abortRetirement = (ended, target);
                await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Status: not InstanceStatus.Running });
                var all = await ReadAssignmentsAsync();
                var remaining = all.Single(job => job.Actor == sibling.Job.Actor);
                Check(abortRetirement is null && await store.ReadFirstRootAsync(Tenant, target.Id, token) is
                    { Status: InstanceStatus.Cancelled, TerminalRevision: 2, ParkAt: null, Jobs: null } &&
                    !all.Any(job => job.Actor == ended.Job.Actor) && (await TimedRowsAsync(ended)).Length == 0 &&
                    remaining.Slot == sibling.Slot && remaining.Attempt == sibling.Attempt && remaining.EnteredAt is not null &&
                    remaining.LeaseUntil == sibling.LeaseUntil,
                    "terminal commit removes only the target's grant and pair without changing the entered sibling");
                var refill = await AssignAsync(jobs[2], "job-c");
                Check(refill is { Slot: 1 } && await store.ReadRootTimedJobPublicationTimeAsync(token) < ended.LeaseUntil &&
                    await store.TryEnterWorkerJobAsync(ended, token) is null && !await store.TryExpireWorkerGrantAsync(ended, token),
                    "the queued sibling can refill the invalidated slot immediately and the old attempt cannot return");
            }

            async Task VerifySuspendedExpiryAsync(Worker owner, bool entered)
            {
                var name = entered ? "suspend-entered" : "suspend-before-entry";
                var jobs = await CreateRetiredOriginAsync(owner, name);
                Identity Job(AdmissionRow row) => new(Tenant, row.Partition, row.Actor, row.Creation, JobKey, row.Generation);
                var a = await store.TryGrantWorkerJobAsync(Job(jobs[0]), "suspended-attempt", 2, TimeSpan.FromSeconds(5), token) ??
                    throw new InvalidOperationException("Missing grant to suspend.");
                var b = await AssignAsync(jobs[1], "live-sibling") ?? throw new InvalidOperationException("Missing live sibling.");
                if (entered)
                    Check(await store.TryEnterWorkerJobAsync(a, token) is not null, "A enters before the authorized suspend command");
                Check(await store.TryEnterWorkerJobAsync(b, token) is not null && await AssignAsync(jobs[2], "queued-sibling") is null,
                    "the other worker enters and the third job is queued at capacity");
                var target = new Contract.ActorRef(await PhysicalReferenceAsync(a));
                var api = await Kernel.Foundation.Postgres.PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(Open, Kind,
                    (tenant, actorRef, command) => ReferenceEquals(tenant, bound) && actorRef == target &&
                        command is Contract.Kinds.Suspend or Contract.Kinds.Resume, cancellationToken: token);
                async Task OperateAsync(string command, bool suspended)
                {
                    var reply = await api.SendAsync(bound, new Contract.Target.Ref(target), name + "-" + command, command, cancellationToken: token);
                    Check(reply.Outcome == Contract.AdmissionOutcome.Accepted, "the operator admits the exact suspend or resume command");
                    await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { } current &&
                        (current.Suspended == suspended || current.ParkAt is not null));
                    Check(await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Status: InstanceStatus.Running, ParkAt: null, Jobs: not null } image &&
                        image.Suspended == suspended, "the operator commits the expected suspension while retaining the running job");
                }
                Task<ResultDisposition> SettleAsync(Grant attempt) => store.CommitWorkerJobResultAsync(attempt,
                    new JobFinished(JobKey, Json.Write("resumed"), null), owner.Fences.Single(), TimeSpan.FromSeconds(35), TimeSpan.FromSeconds(30), token);
                await OperateAsync(Contract.Kinds.Suspend, suspended: true);
                var suspended = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                var before = (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor);
                var sibling = (await ReadAssignmentsAsync()).Single(row => row.Actor == b.Job.Actor);
                Check(await store.ReadRootTimedJobPublicationTimeAsync(token) < a.LeaseUntil && !await store.TryExpireWorkerGrantAsync(a, token) &&
                    await store.TryEnterWorkerJobAsync(a, token) is null && await SettleAsync(a) == ResultDisposition.Refused,
                    "suspension disallows entry and result delivery without expiring a valid worker lease early");
                while (await store.ReadRootTimedJobPublicationTimeAsync(token) < a.LeaseUntil) await Task.Delay(20, token);
                Check(await store.TryExpireWorkerGrantAsync(a, token) && !await store.TryExpireWorkerGrantAsync(a, token),
                    "the expired exact attempt releases its slot once while the executing actor remains suspended");
                var refill = await store.TryGrantWorkerJobAsync(Job(jobs[2]), "refill-sibling", 2, TimeSpan.FromSeconds(2), token);
                var after = await ReadAssignmentsAsync();
                Check(refill is { Slot: 1 } && after.Single(row => row.Actor == b.Job.Actor) == sibling &&
                    after.Single(row => row.Actor == a.Job.Actor) == (before with { Slot = null, Worker = null, Attempt = null, LeaseUntil = null, EnteredAt = null }) &&
                    await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Suspended: true, ParkAt: null } unchanged &&
                    unchanged.Revision == suspended.Revision && unchanged.Jobs == suspended.Jobs &&
                    (await TimedRowsAsync(a)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]) &&
                    await AssignAsync(jobs[0], "withheld") is null,
                    "only the worker attempt changes, an independent sibling refills the slot, and new work stays withheld during suspension");
                while (await store.ReadRootTimedJobPublicationTimeAsync(token) < refill!.LeaseUntil) await Task.Delay(20, token);
                Check(await store.TryExpireWorkerGrantAsync(refill!, token), "the temporary sibling grant releases capacity before resume");
                await OperateAsync(Contract.Kinds.Resume, suspended: false);
                var replacement = await AssignAsync(jobs[0], "replacement-after-resume");
                Check(replacement is { AttemptNumber: 2 } && replacement.Job == a.Job && replacement.Deadline == a.Deadline &&
                    replacement.Attempt != a.Attempt && await store.TryEnterWorkerJobAsync(a, token) is null &&
                    await SettleAsync(a) == ResultDisposition.Refused && await store.TryEnterWorkerJobAsync(replacement, token) is not null,
                    "resume allows only the fresh attempt for the same job and original deadline");
            }

            async Task VerifyRunningDeadlinesAsync(Worker owner)
            {
                foreach (var scenario in new[] { "grant", "queued", "entered", "timely-result" })
                {
                    var laterJob = scenario == "grant";
                    var target = await StartAsync(DeadlineFixture + "-" + scenario, laterJob ? LaterDeadlineFixture : DeadlineFixture);
                    await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: 1 });
                    var root = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                    async Task<AdmissionRow[]> RowsAsync() => (await ReadAssignmentsAsync()).Where(job => job.Actor == root.Actor.Id).ToArray();
                    var queued = (await RowsAsync()).ToDictionary(job => job.Generation);
                    Identity Job(long generation, string key) => new(Tenant, queued[generation].Partition, root.Actor.Id, root.Actor.Creation, key, generation);
                    var identity = Job(laterJob ? 1 : 0, JobKey);
                    var sibling = Job(laterJob ? 0 : 1, SiblingJob);
                    var refill = Job(2, QueuedJob);
                    Task<Grant?> GrantAsync(Identity job) => store.TryGrantWorkerJobAsync(job, "deadline-fixture", 2, TimeSpan.FromMinutes(1), token);
                    var older = laterJob ? await GrantAsync(sibling) ?? throw new InvalidOperationException("Missing older grant.") : null;
                    var a = scenario == "queued" ? null : await GrantAsync(identity) ?? throw new InvalidOperationException("Missing deadline grant.");
                    var b = older ?? await GrantAsync(sibling) ?? throw new InvalidOperationException("Missing sibling grant.");
                    if (laterJob)
                        Check(a is { Job.Generation: 1, Slot: 2 } && b is { Job.Generation: 0, Slot: 1 } && a.Deadline < b.Deadline,
                            "the younger job has the earlier deadline and the older grant keeps the first slot");
                    var c = a is null ? await GrantAsync(refill) : null;
                    Check(await store.TryEnterWorkerJobAsync(b, token) is not null &&
                        (a is null ? c is { Slot: 2 } : await GrantAsync(refill) is null),
                        $"{scenario}: the two active grants occupy capacity independently of entry");
                    if (scenario is "entered" or "timely-result")
                        Check(await store.TryEnterWorkerJobAsync(a!, token) is not null, $"{scenario}: the worker enters before the original deadline");
                    var outcomes = new JobFinished(JobKey, Json.Write("on time"), null);
                    Task<ResultDisposition> SettleAsync() => store.CommitWorkerJobResultAsync(a!, outcomes, owner.Fences.Single(),
                        TimeSpan.FromSeconds(35), TimeSpan.FromSeconds(30), token);
                    var timely = scenario == "timely-result";
                    if (timely)
                        Check(await SettleAsync() == ResultDisposition.Accepted, "a worker result can commit before the original deadline");
                    var before = (await RowsAsync()).OrderBy(row => row.Generation).ToArray();
                    if (scenario == "grant")
                        abortDeadline = (identity, async () =>
                        {
                            Check((await RowsAsync()).OrderBy(row => row.Generation).SequenceEqual(before) &&
                                (await ReadTimedJobAsync(identity)).Select(row => row.Kind).SequenceEqual([Kinds.JobDeadline, Kinds.Job]) &&
                                await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Status: InstanceStatus.Running, Revision: 1 },
                                "rollback restores the exact slots and timed pair before the fenced commit retries");
                        });
                    var due = queued[identity.Generation].Deadline;
                    while (await store.ReadRootTimedJobPublicationTimeAsync(token) < due) await Task.Delay(20, token);
                    if (!timely)
                        await DriveAsync(owner, async () => (await ReadTimedJobAsync(identity)) is [{ Kind: Kinds.JobFinished }]);
                    var result = (await ReadTimedJobAsync(identity)).Single();
                    var row = await store.ReadFirstRootAsync(Tenant, target.Id, token);
                    Check(result.Kind == Kinds.JobFinished && Json.Read<JobFinished>(result.Payload) ==
                            (timely ? outcomes : new JobFinished(JobKey, null, "timeout")) && abortDeadline is null &&
                        row is { Status: InstanceStatus.Running } && !actor.AppliedDeadline.ContainsKey(target.Id),
                        $"{scenario}: one exact durable result exists before workflow application");
                    var after = (await RowsAsync()).OrderBy(entry => entry.Generation).ToArray();
                    Check(timely ? after.SequenceEqual(before) : after.SequenceEqual(before.Where(entry => entry.Generation != identity.Generation)),
                        timely ? "the deadline leaves the previously accepted receipt and sibling unchanged" :
                            $"{scenario}: the committed timeout removes only its own assignment");
                    if (c is null)
                        Check(await GrantAsync(refill) is { } granted && granted.Slot == a!.Slot,
                            $"{scenario}: the committed conversion frees its exact slot before workflow application");
                    if (a is not null)
                        Check(await store.TryEnterWorkerJobAsync(a, token) is null &&
                            await SettleAsync() == (timely ? ResultDisposition.AlreadyAccepted : ResultDisposition.Refused),
                            $"{scenario}: the former worker cannot enter or replace the durable disposition");
                    if (timely)
                    {
                        // This control qualifies recovery of a previously committed worker outcome after its original deadline.
                        var epoch = owner.Epoch;
                        await owner.ReleaseAsync(token);
                        Check(!owner.Owns && await new DurableHost([owner]).ActivateAsync(0, token) == owner && owner.Epoch > epoch &&
                            (await ReadTimedJobAsync(identity)).SequenceEqual([result]) &&
                            (await RowsAsync()).Single(entry => entry.Generation == identity.Generation) == before[0],
                            "a fresh activation retains the timely result and its receipt after the original deadline");
                    }
                    await DriveAsync(owner, async () =>
                        await store.ReadFirstRootAsync(Tenant, target.Id, token) is { } current && current.Revision > row!.Revision);
                    Check(await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Status: InstanceStatus.Running } applied &&
                        JobRegistry.Read(applied.Jobs).Select(job => job.Key).SequenceEqual([SiblingJob, QueuedJob]) &&
                        actor.AppliedDeadline[target.Id] == Json.Read<JobFinished>(result.Payload) && (await ReadTimedJobAsync(identity)).Length == 0,
                        $"{scenario}: the running workflow applies exactly one disposition and retains both other jobs");
                }
            }

            async Task<TimedObservation[]> ReadTimedJobAsync(Identity job)
            {
                await using var db = Open();
                return await db.Database.SqlQuery<TimedObservation>($"""
                    SELECT "Kind", "Payload" FROM "Messages" WHERE "Target" = {job.Actor} AND "Partition" = {job.Partition}
                        AND "InboxScope" = {EfStore.RootTimedJobScope} AND "JobGeneration" = {job.Generation} AND NOT "Done"
                    ORDER BY "Seq"
                    """).ToArrayAsync(token);
            }

            async Task<(Grant Expired, Grant Replacement)> ReplaceExpiredAttemptAsync(EfStore backing)
            {
                var root = (await backing.ReadFirstRootAsync(Tenant, rollback.Id, token))!;
                var row = (await ReadAssignmentsAsync()).Single(job => job.Actor == root.Actor.Id);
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
                return (lost, next!);
            }

            async Task VerifySettlementAsync(Worker owner, EfStore backing, Grant healthy, PartitionFence oldFence, Grant expired, Grant replacement)
            {
                var success = new JobFinished(JobKey, Json.Write("accepted"), null);
                var error = new JobFinished(JobKey, null, "qualified worker error");
                var retention = TimeSpan.FromSeconds(4);
                var lease = TimeSpan.FromSeconds(35);
                async Task<ResultDisposition> SettleAsync(Grant grant, JobFinished outcome) =>
                    await backing.CommitWorkerJobResultAsync(grant, outcome, owner.Fences.Single(), lease,
                        outcome.Error is null ? retention : TimeSpan.FromSeconds(30), token);
                Check(await backing.CommitWorkerJobResultAsync(healthy, success, oldFence, lease, retention, token) == ResultDisposition.Refused &&
                    await SettleAsync(expired, success) == ResultDisposition.Refused,
                    "the former workflow owner and an expired worker both fail settlement");
                var before = await TimedRowsAsync(healthy);
                Check(before.SequenceEqual([Kinds.JobDeadline, Kinds.Job]), "the healthy transferred worker still has its exact pending pair");
                observe.AbortResult = true;
                try
                {
                    await SettleAsync(healthy, success);
                    throw new InvalidOperationException("The injected failure must abort the complete settlement transaction.");
                }
                catch (Exception failure) when (!observe.AbortResult && failure.ToString().Contains(Injected, StringComparison.Ordinal)) { }
                var held = (await ReadAssignmentsAsync()).Single(job => job.Actor == healthy.Job.Actor);
                Check((await TimedRowsAsync(healthy)).SequenceEqual(before) && held.Slot == healthy.Slot && held.ReceiptUntil is null,
                    "failed result acceptance rolls back the inbox conversion, slot release and receipt together");
                Check(await SettleAsync(healthy, success) == ResultDisposition.Accepted,
                    "current workflow owner accepts the same healthy worker after owner transfer");
                var accepted = (await ReadAssignmentsAsync()).Single(job => job.Actor == healthy.Job.Actor);
                Check(accepted is { Slot: null, ReceiptUntil: not null } &&
                    (await TimedRowsAsync(healthy)).SequenceEqual([Kinds.JobFinished]),
                    "one committed acknowledgement releases the slot and leaves one independently pending result");
                Check(await SettleAsync(healthy, success) == ResultDisposition.AlreadyAccepted &&
                    await SettleAsync(healthy, error) == ResultDisposition.Refused &&
                    !await backing.ForgetExpiredWorkerResultAsync(healthy.Job, token),
                    "an identical lost reply replays while changes are refused and early cleanup keeps the acknowledgement");
                while (await backing.ReadRootTimedJobPublicationTimeAsync(token) < accepted.ReceiptUntil!.Value) await Task.Delay(20, token);
                Check(await SettleAsync(healthy, success) == ResultDisposition.Refused &&
                    await backing.ForgetExpiredWorkerResultAsync(healthy.Job, token) && !await backing.ForgetExpiredWorkerResultAsync(healthy.Job, token) &&
                    (await TimedRowsAsync(healthy)).SequenceEqual([Kinds.JobFinished]),
                    "expiry refuses even before cleanup and the bounded keyed deletion cannot discard the pending result");
                Check(await SettleAsync(replacement, error) == ResultDisposition.Accepted,
                    "a replacement attempt records the exact error using the same settlement path as success");
                await DriveAsync(owner, () => Task.FromResult(actor.Applied.Count == 2));
                Check(actor.Applied[await PhysicalReferenceAsync(healthy)] is { Result: not null, Error: null } applied && applied.Result == success.Result &&
                    actor.Applied[await PhysicalReferenceAsync(replacement)] is { Result: null, Error: "qualified worker error" } &&
                    (await TimedRowsAsync(healthy)).Length == 0 && (await TimedRowsAsync(replacement)).Length == 0 &&
                    await SettleAsync(replacement, error) == ResultDisposition.AlreadyAccepted,
                    "the owner applies each recorded result once, preserving success and failure and allowing error replay after consumption");
                var ended = new Contract.ActorRef(await PhysicalReferenceAsync(replacement));
                await RetireAsync(owner, backing, ended, "retire-settled-workflow");
                Check(await SettleAsync(replacement, error) == ResultDisposition.AlreadyAccepted &&
                    await backing.ReadFirstRootAsync(Tenant, ended.Id, token) is null &&
                    (await TimedRowsAsync(replacement)).Length == 0,
                    "retirement preserves the bounded receipt without reviving or reapplying workflow work");
            }

            async Task<string> PhysicalReferenceAsync(Grant grant)
            {
                await using var db = Open();
                return await db.Database.SqlQuery<string>($"""
                    SELECT "Reference" AS "Value" FROM "FoundationRootBirths" WHERE "Actor" = {grant.Job.Actor}
                        AND "Tenant" = {grant.Job.Tenant} AND "Creation" = {grant.Job.Creation}
                    """).SingleAsync(token);
            }

            async Task<string[]> TimedRowsAsync(Grant grant)
            {
                await using var db = Open();
                return await db.Database.SqlQuery<string>($"""
                    SELECT "Kind" AS "Value" FROM "Messages" WHERE "Target" = {grant.Job.Actor}
                        AND "Partition" = {grant.Job.Partition} AND "InboxScope" = {EfStore.RootTimedJobScope} AND NOT "Done"
                    ORDER BY "Seq"
                    """).ToArrayAsync(token);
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
                await RetireAsync(owner, store, parent, operation + "-retire");
                await DriveAsync(owner, async () => (await ReadAssignmentsAsync()).Count(job => job.OriginActor == ended.Actor.Id) == 3);
                var jobs = (await ReadAssignmentsAsync()).Where(job => job.OriginActor == ended.Actor.Id).OrderBy(job => job.Actor, StringComparer.Ordinal).ToArray();
                Check(jobs.All(job => job is { Creation: 1, OriginCreation: 1, Generation: 0, Slot: null } &&
                        job.Actor != job.OriginActor && job.JobKey == DurableKeyJson.Write(JobKey)) &&
                    jobs.Select(job => job.Actor).Distinct().Count() == 3,
                    "three exact queued siblings retain the authenticated retired origin and use no slots");
                return jobs;
            }

            async Task RetireAsync(Worker owner, EfStore backing, Contract.ActorRef actor, string operation)
            {
                var ended = (await backing.ReadFirstRootAsync(Tenant, actor.Id, token))!;
                await using var cursorDb = Open();
                var cursor = postgres ? await pg.OpenJournalCursorAsync(token)
                    : await SqliteRootAdmission.ReadSelectionCursorAsync(cursorDb, token);
                var selection = PostgresRootSelection.SealTerminal(cursor, Tenant, actor.Id, ended.TerminalRevision!.Value, ended.TerminalAt!.Value);
                var deletion = postgres
                    ? await new PostgresRootIngress(pg, Kind, (_, _) => true, (_, _) => true).SendAsync(bound, new Contract.Target.Ref(actor),
                        operation, Contract.Kinds.Delete, Json.Write(new Contract.OperatorCommand(selection)), cancellationToken: token)
                    : await sqlite.OperateAsync(Tenant, actor, operation, Contract.Kinds.Delete, selection, null, null, token);
                Check(deletion.Outcome == Contract.AdmissionOutcome.Accepted, "ordinary operator admission accepts retirement of the exact actor");
                await DriveAsync(owner, async () => await backing.ReadFirstRootAsync(Tenant, actor.Id, token) is null);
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
                        "Slot", "Worker", "Attempt", "LeaseUntil", "AttemptNumber", "EnteredAt", "ReceiptUntil" FROM "FoundationWorkerAssignments" WHERE "Tenant" = {Tenant}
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

    private sealed record TimedObservation(string Kind, string Payload);

    private sealed record AdmissionCounts(long Jobs, long Births, long Messages);

    private sealed record AdmissionRow(int Partition, string Actor, long Creation, long Generation, string JobKey, long Deadline,
        int OriginPartition, string OriginActor, long OriginCreation, int? Slot, string? Worker, string? Attempt, long? LeaseUntil, int AttemptNumber, long? EnteredAt, long? ReceiptUntil);

    private static void Check(bool success, string witness)
    {
        if (!success) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
    }

    private sealed class TransactionProbe : DbCommandInterceptor
    {
        internal bool AbortAdmission { get; set; }
        internal bool AbortResult { get; set; }
        internal bool AbortRemoval { get; set; }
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
            if (AbortRemoval && command.CommandText.StartsWith("DELETE FROM \"FoundationWorkerAssignments\"", StringComparison.Ordinal))
            {
                Check(command.Transaction is not null && result == 1, "terminal grant removal is staged inside the fenced checkpoint transaction");
                AbortRemoval = false;
                throw new InvalidOperationException(Injected);
            }
            if (AbortResult && command.CommandText.StartsWith("UPDATE \"FoundationWorkerAssignments\"", StringComparison.Ordinal) &&
                command.CommandText.Contains("\"ReceiptUntil\" =", StringComparison.Ordinal))
            {
                Check(command.Transaction is not null && result == 1, "the receipt and released slot are staged inside the fenced result transaction");
                AbortResult = false;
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
        internal bool AbortCommit { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!AbortCommit) return ValueTask.FromResult(result);
            AbortCommit = false;
            throw new InvalidOperationException(Injected);
        }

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
        internal Dictionary<string, JobFinished> Applied { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, JobFinished> AppliedDeadline { get; } = new(StringComparer.Ordinal);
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
            if (turn.Inbox is [{ Kind: Contract.Kinds.Suspend or Contract.Kinds.Resume }]) return ValueTask.CompletedTask;
            if (turn.Inbox is [{ Kind: Contract.Kinds.Terminate }])
                turn.End(Contract.ActorStatus.Cancelled);
            else if (turn.Header.TypeData == "parent")
            {
                for (var index = 0; index < 3; index++) turn.Start(new(Kind, "carrier"), detached: true);
                turn.End(Contract.ActorStatus.Finished);
            }
            else if (turn.Header.TypeData is DeadlineFixture or LaterDeadlineFixture)
            {
                if (turn.Inbox is [{ Kind: Contract.Kinds.JobFinished, Payload: { } result }])
                {
                    AppliedDeadline.Add(turn.Header.Ref.Id, Json.Read<JobFinished>(result));
                    turn.State = result;
                }
                else
                {
                    if (turn.Header.TypeData == LaterDeadlineFixture) turn.StartJob(SiblingJob, timeout: TimeSpan.FromMinutes(2));
                    turn.StartJob(JobKey, timeout: TimeSpan.FromSeconds(4));
                    if (turn.Header.TypeData == DeadlineFixture) turn.StartJob(SiblingJob, timeout: TimeSpan.FromMinutes(2));
                    turn.StartJob(QueuedJob, timeout: TimeSpan.FromMinutes(2));
                    turn.State = Json.Write(checked(turn.Now + 4_000));
                }
            }
            else if (turn.Inbox is [{ Kind: Contract.Kinds.JobFinished, Payload: { } payload }])
            {
                var outcome = Json.Read<JobFinished>(payload);
                Applied.Add(turn.Header.Ref.Id, outcome);
                turn.State = payload;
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
