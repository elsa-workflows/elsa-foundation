using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Contract = Kernel.Foundation.Contracts;
using Grant = Kernel.EntityFramework.EfStore.WorkerJobGrant;
using Identity = Kernel.EntityFramework.EfStore.WorkerJobIdentity;
using ResultDisposition = Kernel.Durable.WorkerResultDisposition;
using Stage = Kernel.EntityFramework.EfStore.StageWorkerCompletion;
using Origin = Kernel.EntityFramework.EfStore.WorkerJobOrigin;

namespace Kernel.Native.Run;

internal static class WorkerAssignmentAdmissionChecks
{
    private const string Kind = "assigned-work-fixture";
    private const string Tenant = "worker-assignment";
    private const string JobKey = "fixture-job";
    private const string DeadlineFixture = "running-deadline";
    private const string BoundWakeLongFixture = "bound-long-deadline";
    private const string BoundWakeRouteFixture = "bound-route-deadline";
    private const string LaterDeadlineFixture = "running-later-job-deadline";
    private const string SiblingJob = "sibling-job";
    private const string QueuedJob = "queued-job";
    private const string HoldResultStop = "hold-result-stop";
    private const string CallbackArguments = "{\"proof\":\"committed body\"}";
    private static readonly TimeSpan DeferredProofBudget = TimeSpan.FromSeconds(7);
    private const string Injected = "Rollback the assigned-work fixture transaction.";
    private const string LostAcknowledgement = "Lose only the committed worker result acknowledgement.";

    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch, bool liveOwner = false, string? hostMode = null, bool renewal = false, int? cascadeJobs = null,
        int cascadeChildren = 1, bool authoredCascade = false, string cascadeCut = "normal", bool stagedCompletion = false,
        bool deferredBudget = false)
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
            var txProbe = new BeginProbe();
            var observe = new TransactionProbe(txProbe);
            var parkProbe = new ParkCascadeProbe(cascadeCut);
            options.AddInterceptors(observe, txProbe, parkProbe);
            var definitions = new SqliteAdmissionDefinitions();
            var eventHost = new RootPublicEventHost(Kind, false);
            KernelDb Open() => postgres ? KernelDb.ForPostgresWorkerAssignmentsQualification(options.Options, eventHost, deferredBudget)
                : KernelDb.ForSqliteRootRuntime(options.Options, definitions, deferredBudget
                    ? StoreFormat.RootDeferredWorkerBudgetQualification : StoreFormat.RootWorkerAssignmentsQualification, eventHost);
            var actor = new FixtureActor(stagedCompletion || deferredBudget, deferredBudget: deferredBudget);
            var partitions = hostMode is null ? 1 : 2;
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
                    await store.CreateAsync(partitions);
                    await store.InstallPreviewRootSchemaAsync(token);
                }
                else await EfStore.InstallSqliteShippedAsync(db, partitions, token);
            }
            await RequireIncompatibleRefusalAsync();
            var pg = new PostgresRootAdmission(Open, TimeSpan.FromMinutes(1));
            var sqlite = new SqliteRootAdmission(Open, TimeSpan.FromMinutes(1), definitions);
            var bound = EmbeddedTenant.Bind(Tenant);
            if (hostMode is not null)
            {
                var immediate = hostMode == "normal";
                var authorityLoss = hostMode is "loss-before" or "loss-after";
                using var receiptProbe = new BoundReceiptProbe(token);
                var rootType = immediate ? DeadlineFixture : BoundWakeLongFixture;
                var primary = await StartAsync("bound-primary", rootType);
                var routes = new List<Contract.ActorRef>();
                if (immediate)
                    for (var index = 0; index < 16; index++)
                        routes.Add(await StartAsync($"bound-other-{index}", BoundWakeRouteFixture));
                var outcome = new JobFinished(JobKey, Json.Write("worker-value"), null);
                var retention = TimeSpan.FromSeconds(45);
                var binding = new QualifiedWorkerResults();
                var loopOptions = new Kernel.Runtime.Hosting.LoopOptions { PollInterval = TimeSpan.FromSeconds(6), BalanceEvery = TimeSpan.FromMilliseconds(350) };
                if (hostMode == "dispose-held-turn") loopOptions = loopOptions with { DisposeDeadline = TimeSpan.FromMilliseconds(250) };
                var hostType = typeof(Kernel.Runtime.Hosting.RuntimeNode);
                await using var runtime = await StartHostAsync("qualified-first", binding);
                await UntilAsync(runtime, () => Task.FromResult(runtime.Runtime.Owns(0) && runtime.Runtime.Owns(1)));
                var original = await ReadEpochsAsync();
                Check(original.Count == 2 && original.Values.All(value => value.Owner == "qualified-first"), "both physical scopes are on the actual provider host");
                var main = await EnterAsync(runtime, primary);
                if (authorityLoss)
                {
                    await VerifyAuthorityLossAsync();
                    return 0;
                }
                if (!immediate)
                {
                    if (hostMode == "contended-admission") await VerifyHeldTurnAsync(dispose: false);
                    else await VerifyHardStopAsync();
                    return 0;
                }

                // Keep heartbeat pulses out of the signal assertion. The scheduler barrier excludes balance and polling.
                var heartbeatEnd = (CancellationTokenSource)hostType.GetField("_heartbeatsExit", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(runtime)!;
                heartbeatEnd.Cancel();
                if (hostType.GetField("_heartbeats", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(runtime) is Task heartbeat)
                    await heartbeat.WaitAsync(token);
                receiptProbe.Arm();
                var replay = await ConfirmAsync(runtime, binding, primary, main, verifyWatchdog: true);
                var alternate = await FindOppositeAsync(runtime, main.Job.Partition);
                var other = await EnterAsync(runtime, alternate);
                Check(other.Job.Partition != main.Job.Partition, "the second real root is on the other physical partition");
                await ConfirmAsync(runtime, binding, alternate, other);
                var after = await ReadEpochsAsync();
                Check(original.All(pair => after[pair.Key].Owner == pair.Value.Owner && after[pair.Key].Epoch == pair.Value.Epoch),
                    "the same owner epoch persists through acceptance and application");
                Check(actor.Entries == 0 && actor.AppliedDeadline[primary.Id] == outcome,
                    "the local model never runs the qualified worker and applies the received value exactly once");
                await runtime.StopAsync(token);
                Check(await binding.SubmitAsync(main, outcome, retention, token) == ResultDisposition.Refused,
                    "the stopped binding cannot return a durable acknowledgement");
                var next = new QualifiedWorkerResults();
                await using var reopened = await StartHostAsync("qualified-next", next);
                await UntilAsync(reopened, () => Task.FromResult(reopened.Runtime.Owns(main.Job.Partition)));
                var successor = (await ReadEpochsAsync())[main.Job.Partition];
                var prior = original[main.Job.Partition];
                Check(successor.Owner == "qualified-next" && successor.Epoch > prior.Epoch, "cold reopen uses a new owner and a higher fence");
                Check(await next.SubmitAsync(main, outcome, retention, token) == ResultDisposition.AlreadyAccepted,
                    "cold binding returns the exact receipt without applying the worker result again");
                Check(await store.ReadFirstRootAsync(Tenant, primary.Id, token) is { } current && current.Revision == replay &&
                    current.State is { } result && Json.Read<JobFinished>(result) == outcome && actor.Entries == 0,
                    "cold replay preserves the same committed revision and output");
                await reopened.StopAsync(token);
                return 0;

                async Task<Kernel.Runtime.Hosting.RuntimeNode> StartHostAsync(string node, QualifiedWorkerResults results)
                {
                    static void OwnerHung(string message) => throw new InvalidOperationException(message);
                    if (postgres)
                    {
                        var edge = Kernel.Foundation.Postgres.PostgresPreviewHosting.CreateRequests(Open, node, Kind);
                        return await Kernel.Foundation.Postgres.PostgresPreviewHosting.StartAsync(Open, node, actor, OwnerHung,
                            loopOptions, token, onFault: null, replies: edge, fenceInBatch: fenceInBatch, workerResults: results);
                    }
                    var path = Path.Combine(directory!.FullName, "assignments.db");
                    var requests = Kernel.Foundation.Sqlite.SqliteEmbeddedHosting.CreateRequests(path, node, Kind,
                        qualificationFormat: StoreFormat.RootWorkerAssignmentsQualification);
                    return await Kernel.Foundation.Sqlite.SqliteEmbeddedHosting.StartFoundationAsync(path, node, actor, OwnerHung,
                        loopOptions, fenceInBatch, token, onFault: null, requests, workerResults: results);
                }

                async Task VerifyAuthorityLossAsync()
                {
                    receiptProbe.Arm(hostMode);
                    var reply = binding.SubmitAsync(main, outcome, retention, token);
                    await receiptProbe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
                    Check(IsWatchingResult(binding) && !reply.IsCompleted, "the held physical settlement registered the owner-path watchdog");
                    var stop = runtime.StopAsync(token).AsTask();
                    receiptProbe.Release.TrySetResult();
                    try
                    {
                        await reply.WaitAsync(TimeSpan.FromSeconds(5), token);
                        throw new InvalidOperationException("The interrupted acknowledgement must be surfaced as uncertain.");
                    }
                    catch (StoreException error) when (error.Message.StartsWith("Injected loss ", StringComparison.Ordinal)) { }
                    await stop;
                    Check(!IsWatchingResult(binding), "the watchdog removes its registration after the failed call");
                    var afterCommit = hostMode == "loss-after";
                    var inbox = await ReadTimedJobAsync(main.Job);
                    var assignment = (await ReadAssignmentsAsync()).Single(row => row.Actor == main.Job.Actor && row.Generation == main.Job.Generation);
                    var prior = await store.ReadFirstRootAsync(Tenant, primary.Id, token);
                    Check(prior is { Revision: 1 } && !actor.AppliedDeadline.ContainsKey(primary.Id) &&
                        (afterCommit ? inbox is [{ Kind: Kinds.JobFinished }] && assignment.ReceiptUntil is not null && assignment.Slot is null :
                            inbox.Select(row => row.Kind).SequenceEqual([Kinds.JobDeadline, Kinds.Job]) && assignment.ReceiptUntil is null && assignment.Slot == main.Slot),
                        "the stopped owner leaves exactly the protected pair or committed result for the cut reached");
                    Check(await binding.SubmitAsync(main, outcome, retention, token) == ResultDisposition.Refused,
                        "the former owner binding does not acknowledge the result after stopping");
                    var next = new QualifiedWorkerResults();
                    await using var successor = await StartHostAsync("qualified-successor", next);
                    await UntilAsync(successor, () => Task.FromResult(successor.Runtime.Owns(main.Job.Partition)));
                    var fence = (await ReadEpochsAsync())[main.Job.Partition];
                    Check(fence.Owner == "qualified-successor" && fence.Epoch > original[main.Job.Partition].Epoch,
                        "the replacement binds the currently owned higher epoch");
                    var recovered = await next.SubmitAsync(main, outcome, retention, token).WaitAsync(TimeSpan.FromSeconds(5), token);
                    Check(recovered == (afterCommit ? ResultDisposition.AlreadyAccepted : ResultDisposition.Accepted),
                        "the same grant can settle after rollback or replay a committed receipt on the new owner");
                    await UntilAsync(successor, async () => await store.ReadFirstRootAsync(Tenant, primary.Id, token) is { Revision: 2, State: { } state } && state.StartsWith('{'));
                    Check(actor.AppliedDeadline.Count == 1 && actor.AppliedDeadline[primary.Id] == outcome && actor.Entries == 0 &&
                        (await ReadTimedJobAsync(main.Job)).Length == 0 && !IsWatchingResult(next),
                        "the surviving owner applied the result once, consumed the rows and cleared its watchdog registration");
                    Console.WriteLine($"authority-loss cut={hostMode} scope={main.Job.Partition} replay={recovered}");
                    await successor.StopAsync(token);
                }

                async Task VerifyHardStopAsync()
                {
                    if (hostMode == "dispose-held-turn")
                    {
                        await VerifyHeldTurnAsync(dispose: true);
                    }
                    else if (hostMode == "kill-queued")
                    {
                        var scheduler = (TaskScheduler)hostType.GetField("_scheduler", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(runtime)!;
                        using var release = new ManualResetEventSlim();
                        using var caller = new CancellationTokenSource();
                        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        var barrier = Task.Factory.StartNew(() => { held.TrySetResult(); release.Wait(token); }, token,
                            TaskCreationOptions.DenyChildAttach, scheduler);
                        Task kill;
                        try
                        {
                            await held.Task.WaitAsync(token);
                            var canceled = binding.SubmitAsync(main, outcome, retention, caller.Token);
                            Check(!canceled.IsCompleted, "the submitted caller is queued behind the held owner scheduler");
                            caller.Cancel();
                            try
                            {
                                await canceled.WaitAsync(TimeSpan.FromSeconds(2), token);
                                throw new InvalidOperationException("The queued caller's cancellation must be observed.");
                            }
                            catch (OperationCanceledException error) when (error.CancellationToken == caller.Token) { }
                            var pending = binding.SubmitAsync(main, outcome, retention, token);
                            Check(!pending.IsCompleted, "the second queued submission has not entered settlement");
                            kill = runtime.KillAsync().AsTask();
                            Check(await pending.WaitAsync(TimeSpan.FromSeconds(2), token) == ResultDisposition.Refused,
                                "the never-dequeued submission is refused before the held scheduler can run");
                        }
                        finally { release.Set(); await barrier; }
                        await kill.WaitAsync(TimeSpan.FromSeconds(5), token);
                    }
                    else
                    {
                        receiptProbe.Arm(hostMode);
                        var reply = binding.SubmitAsync(main, outcome, retention, token);
                        Task kill;
                        try
                        {
                            await receiptProbe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
                            var watched = WatchedResultCancellation(binding);
                            Check(watched is not null && !reply.IsCompleted, "the actual physical call is held under the owner watchdog");
                            var cancelEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            using var unblockCancellation = new ManualResetEventSlim();
                            using var holdCancellation = watched!.Token.Register(() =>
                            {
                                cancelEntered.TrySetResult();
                                unblockCancellation.Wait(token);
                            });
                            try
                            {
                                kill = Task.Run(() => runtime.KillAsync().AsTask(), token);
                                await cancelEntered.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
                                try
                                {
                                    await reply.WaitAsync(TimeSpan.FromSeconds(2), token);
                                    throw new InvalidOperationException("The in-flight submission must report uncertainty.");
                                }
                                catch (StoreException error) when (error.Failure == Failure.Unknown)
                                {
                                    Check(!receiptProbe.Release.Task.IsCompleted && !kill.IsCompleted,
                                        "hard stop reports uncertainty before the physical call and its cancellation complete");
                                }
                            }
                            finally { unblockCancellation.Set(); }
                        }
                        finally { receiptProbe.Release.TrySetResult(); }
                        await kill.WaitAsync(TimeSpan.FromSeconds(5), token);
                    }

                    Check(await binding.SubmitAsync(main, outcome, retention, token).WaitAsync(TimeSpan.FromSeconds(2), token) == ResultDisposition.Refused,
                        "the stopped endpoint promptly refuses a later submission");
                    var fence = (await ReadEpochsAsync())[main.Job.Partition];
                    Check(fence.Owner == original[main.Job.Partition].Owner && fence.Epoch == original[main.Job.Partition].Epoch,
                        "hard stop never releases or changes the abandoned fence");
                    var assignment = (await ReadAssignmentsAsync()).Single(row => row.Actor == main.Job.Actor && row.Generation == main.Job.Generation);
                    var inbox = await ReadTimedJobAsync(main.Job);
                    var image = await store.ReadFirstRootAsync(Tenant, primary.Id, token);
                    Check(image is { Revision: 1 } && actor.AppliedDeadline.Count == 0 && actor.Entries == 0 && !IsWatchingResult(binding) &&
                        (hostMode == "kill-after"
                            ? assignment is { Slot: null, LeaseUntil: null, ReceiptUntil: not null } &&
                                inbox is [{ Kind: Kinds.JobFinished, Payload: not null } recorded] && Json.Read<JobFinished>(recorded.Payload) == outcome
                            : assignment.Slot == main.Slot && assignment.ReceiptUntil is null &&
                                inbox.Select(row => row.Kind).SequenceEqual([Kinds.JobDeadline, Kinds.Job])),
                        "the hard cut preserves the exact durable winner without applying it or leaving a watchdog registration");
                }

                async Task VerifyHeldTurnAsync(bool dispose)
                {
                    var attachment = typeof(QualifiedWorkerResults).GetField("_attachment", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(binding)!;
                    var owner = (Worker)attachment.GetType().GetProperty("Owner")!.GetValue(attachment)!;
                    var turnLock = typeof(Worker).GetField("_turnSync", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
                    using var release = new ManualResetEventSlim();
                    using var caller = new CancellationTokenSource();
                    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    actor.HoldWithholds = () =>
                    {
                        if (!Monitor.IsEntered(turnLock)) return;
                        entered.TrySetResult();
                        release.Wait(token);
                    };
                    Task<ResultDisposition> pending;
                    try
                    {
                        var admitted = postgres
                            ? await new PostgresRootIngress(pg, Kind, (_, _) => true, (_, _) => true).SendAsync(bound, new Contract.Target.Ref(primary),
                                HoldResultStop, HoldResultStop, cancellationToken: token)
                            : await sqlite.SendAsync(Tenant, primary, HoldResultStop, HoldResultStop, null, null, null, token);
                        Check(admitted.Outcome == Contract.AdmissionOutcome.Accepted, "the running root admits the authored turn used to hold Withholds");
                        await runtime.WakeAsync(new InstanceRef(main.Job.Actor), token);
                        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
                        var canceled = await SubmitWhileHeldAsync(caller.Token);
                        Check(!canceled.IsCompleted, "the submitted caller returns its pending Task while Withholds owns the turn lock");
                        caller.Cancel();
                        try
                        {
                            await canceled.WaitAsync(TimeSpan.FromSeconds(1), token);
                            throw new InvalidOperationException("The queued caller's cancellation must be observed.");
                        }
                        catch (OperationCanceledException error) when (error.CancellationToken == caller.Token) { }
                        pending = await SubmitWhileHeldAsync(token);
                        Check(!pending.IsCompleted && !release.IsSet, "a healthy result queues during the held authored turn without entering settlement");
                        if (dispose)
                        {
                            await Task.Run(() => runtime.DisposeAsync().AsTask(), token).WaitAsync(TimeSpan.FromSeconds(4), token);
                            Check(runtime.LastError is TimeoutException && !release.IsSet &&
                                await pending.WaitAsync(TimeSpan.FromSeconds(1), token) == ResultDisposition.Refused,
                                "dispose keeps its bound and refuses the queued result while authored Withholds still holds the owner lock");
                            var late = await SubmitWhileHeldAsync(token);
                            Check(await late.WaitAsync(TimeSpan.FromSeconds(1), token) == ResultDisposition.Refused && !release.IsSet,
                                "a submission after closure refuses promptly without waiting for the authored Withholds callback");
                        }
                    }
                    finally
                    {
                        actor.HoldWithholds = null;
                        release.Set();
                    }
                    if (dispose)
                        await runtime.KillAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), token);
                    else
                    {
                        Check(await pending.WaitAsync(TimeSpan.FromSeconds(5), token) == ResultDisposition.Accepted,
                            "ordinary owner contention does not reject the eligible result");
                        await UntilAsync(runtime, async () => await store.ReadFirstRootAsync(Tenant, primary.Id, token) is { Revision: 3 });
                        Check(actor.AppliedDeadline[primary.Id] == outcome && actor.Entries == 0 &&
                            (await ReadTimedJobAsync(main.Job)).Length == 0 && (await ReadEpochsAsync())[main.Job.Partition].Epoch == original[main.Job.Partition].Epoch,
                            "only the uncanceled submission applies, once on the same live epoch");
                        await runtime.StopAsync(token);
                    }

                    Task<Task<ResultDisposition>> SubmitWhileHeldAsync(CancellationToken callerToken) =>
                        Task.Factory.StartNew(() => binding.SubmitAsync(main, outcome, retention, callerToken), token,
                            TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(1), token);
                }

                static bool IsWatchingResult(QualifiedWorkerResults endpoint) => WatchedResultCancellation(endpoint) is not null;

                static CancellationTokenSource? WatchedResultCancellation(QualifiedWorkerResults endpoint)
                {
                    var attachment = typeof(QualifiedWorkerResults).GetField("_attachment", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(endpoint)!;
                    var watchdog = attachment.GetType().GetProperty("Watchdog")!.GetValue(attachment)!;
                    var calls = (System.Collections.IEnumerable)watchdog.GetType().GetField("_calls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(watchdog)!;
                    lock (calls)
                    {
                        var call = calls.Cast<object>().SingleOrDefault(item =>
                            Equals(item.GetType().GetProperty("What")!.GetValue(item), "qualified worker result"));
                        return (CancellationTokenSource?)call?.GetType().GetProperty("Close")!.GetValue(call);
                    }
                }

                async Task<Dictionary<int, PartitionEntity>> ReadEpochsAsync()
                {
                    await using var db = Open();
                    return await db.Partitions.AsNoTracking().ToDictionaryAsync(partition => partition.Id, token);
                }

                async Task UntilAsync(Kernel.Runtime.Hosting.RuntimeNode host, Func<Task<bool>> condition)
                {
                    while (!await condition())
                    {
                        if (host.LastError is Exception failure)
                            throw new InvalidOperationException("The qualified provider host reported an error.", failure);
                        await Task.Delay(20, token);
                    }
                }

                async Task<Contract.ActorRef> FindOppositeAsync(Kernel.Runtime.Hosting.RuntimeNode host, int partition)
                {
                    foreach (var target in routes)
                    {
                        await UntilAsync(host, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: 1 });
                        var root = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                        if (host.ScopeOf(new InstanceRef(root.Actor.Id)) != partition) return target;
                    }
                    throw new InvalidOperationException("The bounded inputs did not populate both partitions.");
                }

                async Task<Grant> EnterAsync(Kernel.Runtime.Hosting.RuntimeNode host, Contract.ActorRef target)
                {
                    await UntilAsync(host, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: 1 });
                    var root = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                    var row = (await ReadAssignmentsAsync()).Single(candidate => candidate.Actor == root.Actor.Id &&
                        candidate.Creation == root.Actor.Creation && candidate.Generation == 0);
                    var identity = new Identity(Tenant, row.Partition, row.Actor, row.Creation, JobKey, row.Generation);
                    var grant = await store.TryGrantWorkerJobAsync(identity, "external-fixture", 2, TimeSpan.FromSeconds(45), token) ??
                        throw new InvalidOperationException("The admitted job needs a valid fixture grant.");
                    Check(await store.TryEnterWorkerJobAsync(grant, token) is not null, "physical grant entered before submission");
                    return grant;
                }

                async Task<long> ConfirmAsync(Kernel.Runtime.Hosting.RuntimeNode host, QualifiedWorkerResults binding,
                    Contract.ActorRef target, Grant grant, bool verifyWatchdog = false)
                {
                    var type = typeof(Kernel.Runtime.Hosting.RuntimeNode);
                    var scheduler = (TaskScheduler)type.GetField("_scheduler", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
                    var due = (long[])type.GetField("_due", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
                    var signal = (SemaphoreSlim)type.GetField("_signal", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
                    using var release = new ManualResetEventSlim();
                    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var watch = Stopwatch.StartNew();
                    await Task.Delay(140, token);
                    var exclusive = Task.Factory.StartNew(() => { entered.TrySetResult(); release.Wait(token); }, token,
                        TaskCreationOptions.DenyChildAttach, scheduler);
                    await entered.Task.WaitAsync(token);
                    Task<ResultDisposition> submitted;
                    Task<ResultDisposition> duplicate;
                    try
                    {
                        var before = due.Select((_, index) => Volatile.Read(ref due[index])).ToArray();
                        Check(before[grant.Job.Partition] > 0, "an observed idle scope has no pending immediate pass");
                        signal.Wait(0); // Nothing on the held scheduler can replenish a previously buffered hint.
                        Check(await binding.SubmitAsync(grant with { Job = grant.Job with { Partition = 1 - grant.Job.Partition } }, outcome, retention, token) == ResultDisposition.Refused &&
                            await binding.SubmitAsync(grant with { Job = grant.Job with { Actor = "invalid-route" } }, outcome, retention, token) == ResultDisposition.Refused &&
                            before.SequenceEqual(due.Select((_, index) => Volatile.Read(ref due[index]))) && signal.CurrentCount == 0,
                            "wrong routed partition and malformed actor address refuse without changing due markers or signaling");
                        watch.Restart();
                        submitted = binding.SubmitAsync(grant, outcome, retention, token);
                        var scope = grant.Job.Partition;
                        Check(Volatile.Read(ref due[scope]) == 0 && Volatile.Read(ref due[1 - scope]) == before[1 - scope] && !submitted.IsCompleted,
                            $"queue admission changes only its intended scope {scope}");
                        duplicate = binding.SubmitAsync(grant, outcome, retention, token);
                        Check(!duplicate.IsCompleted && signal.CurrentCount == 1,
                            "submissions signal the sleeping owner and coalesce a pending wake before any scheduler pass");
                    }
                    finally { release.Set(); await exclusive; }
                    CancellationTokenSource? firstWatch = null;
                    if (verifyWatchdog)
                    {
                        try
                        {
                            await receiptProbe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
                            firstWatch = WatchedResultCancellation(binding);
                            Check(!submitted.IsCompleted && firstWatch is not null,
                                "the real hosted receipt query is in flight under the existing owner-path watchdog");
                        }
                        finally { receiptProbe.Release.TrySetResult(); }
                    }
                    var disposition = await submitted.WaitAsync(TimeSpan.FromSeconds(10), token);
                    var elapsed = watch.ElapsedMilliseconds;
                    if (firstWatch is not null)
                        Check(!ReferenceEquals(firstWatch, WatchedResultCancellation(binding)),
                            "the first settlement clears its own watchdog registration before acknowledgement");
                    var accepted = (await ReadAssignmentsAsync()).Single(row => row.Actor == grant.Job.Actor && row.Generation == grant.Job.Generation);
                    var commitTime = accepted.ReceiptUntil - (long)retention.TotalMilliseconds;
                    Check(disposition == ResultDisposition.Accepted && accepted.Slot is null && accepted.Deadline == grant.Deadline &&
                        commitTime is not null && commitTime < grant.Deadline && elapsed < 1_000,
                        "original receipt commits before the unchanged deadline and releases its slot");
                    Check(await duplicate.WaitAsync(TimeSpan.FromSeconds(5), token) == ResultDisposition.AlreadyAccepted,
                        "the duplicate queued submission replays the exact committed receipt");
                    await UntilAsync(host, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: >= 2, State: { } state } && state.StartsWith('{'));
                    var applied = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                    Check(Json.Read<JobFinished>(applied.State!) == outcome && (await ReadTimedJobAsync(grant.Job)).Length == 0,
                        "the current owner consumes the exact worker value once");
                    Console.WriteLine($"timing {hostMode} scope={grant.Job.Partition} elapsed_ms={elapsed} before_deadline_ms={grant.Deadline - commitTime}");
                    return applied.Revision;
                }
            }

            var expectedRollback = false;
            Exception? commitError = null;
            (Grant Grant, Contract.ActorRef Target)? abortRetirement = null;
            (Identity Job, Func<Task> CheckRollback)? abortDeadline = null;
            Action? atIdleCutoff = null;
            var proxy = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
            var control = (PostgresRootParkOpeningChecks.ObservedCommit)(object)proxy;
            control.Store = store;
            control.Write = async (batch, ct) =>
            {
                try { return await ObserveCommitAsync(batch, ct); }
                catch (Exception error) { commitError = error; throw; }
            };

            if (deferredBudget)
                return await VerifyDeferredBudgetAsync();
            if (stagedCompletion)
                return await VerifyCompletionStagingAsync();
            if (cascadeJobs is { } count)
                return await VerifyCascadePageAsync(count);
            var rollback = await StartAsync("atomic-birth", "waiting");

            async Task<int> VerifyDeferredBudgetAsync()
            {
                control.Write = async (batch, ct) =>
                {
                    try
                    {
                        var result = await store.CommitAsync(batch, ct);
                        Console.WriteLine($"deferred fixture commit: landed={result.Landed} sends={string.Join(",", batch.Turns.SelectMany(turn => turn.Sent).Select(message => message.Kind))} operators={string.Join(",", batch.Turns.Select(turn => turn.FoundationRootOperator?.Kind))}");
                        return result;
                    }
                    catch (Exception error)
                    {
                        commitError = error;
                        throw;
                    }
                };
                var (first, originalSink, originalAdapter) = await OpenOwnerAsync(store, "before-deferred");
                await using var releaseFirst = first;
                var jobs = await CreateRetiredOriginAsync(first, "deferred-origin");
                var job = new Identity(Tenant, jobs[0].Partition, jobs[0].Actor, jobs[0].Creation, JobKey, jobs[0].Generation);
                var ordinary = await StartAsync("deferred-waiting-control", "waiting");
                await DriveAsync(first, async () => await store.ReadFirstRootAsync(Tenant, ordinary.Id, token) is not null);
                var waitedRoot = (await store.ReadFirstRootAsync(Tenant, ordinary.Id, token))!;
                var waiting = (await ReadAssignmentsAsync()).Single(row => row.Actor == waitedRoot.Actor.Id);
                Check(jobs.All(row => row.Deadline == 0 && row.EnteredAt is null && row.Slot is null) &&
                    waiting.Deadline > 0 && (await ReadTimedAsync(job)).Count == 0,
                    "the committed retired-origin requests are dormant, and ordinary awaited work already has a deadline");
                var source = await ReadDormantAsync(job);
                await UntilClockAsync(await store.ReadRootTimedJobPublicationTimeAsync(token) + (long)DeferredProofBudget.TotalMilliseconds);
                var preEntry = await GrantAsync(job, 0, TimeSpan.FromMilliseconds(250));
                await UntilClockAsync(preEntry.LeaseUntil);
                Check(await store.TryExpireWorkerGrantAsync(preEntry, token) && !await store.TryExpireWorkerGrantAsync(preEntry, token) &&
                    (await ReadTimedAsync(job)).Count == 0 && await ReadDormantAsync(job) == source && actor.Entries == 0,
                    "an expired pre-entry lease releases its slot once without arming or losing the source");
                var grant = await GrantAsync(job, 1, TimeSpan.FromMinutes(1));
                Check(grant.Slot == preEntry.Slot && grant.Attempt != preEntry.Attempt && grant.AttemptNumber == 2,
                    "the authorized pre-entry replacement takes the released slot and a new identity");
                Check(grant.Deadline == 0 && (await ReadTimedAsync(job)).Count == 0 && await ReadDormantAsync(job) == source &&
                    await new QualifiedWorkerResults().RunDeferredAsync(grant, grant.Worker, originalAdapter, token) is null,
                    "queued work outlives its budget and the lease-only grant cannot execute without an owner endpoint");

                var pending = originalSink.RunDeferredAsync(grant, grant.Worker, originalAdapter, token);
                Check(!pending.IsCompleted, "arming waits in the serialized owner queue");
                var epoch = first.EpochOf(0);
                await first.ReleaseAsync(token);
                Check(await pending.WaitAsync(token) is null && await ReadDormantAsync(job) == source &&
                    (await ReadTimedAsync(job)).Count == 0 && actor.Entries == 0,
                    "authority transfer before dequeue refuses the old request without consuming its grant or budget");

                var nextStore = Store();
                var (next, nextSink, nextAdapter) = await OpenOwnerAsync(nextStore, "arm-deferred");
                await using var releaseNext = next;
                actor.QualifiedCallback = async (call, _) =>
                {
                    var entered = (await ReadAssignmentsAsync()).Single(row => row.Actor == job.Actor);
                    Check(call.Actor.Id == await PhysicalReferenceAsync(grant) && call.Tenant == Tenant && call.Key == JobKey &&
                        call.Arguments == CallbackArguments && call.AttemptId == grant.Attempt && call.AttemptNumber == grant.AttemptNumber &&
                        call.Deadline == entered.Deadline && entered.Deadline - entered.EnteredAt == (long)DeferredProofBudget.TotalMilliseconds &&
                        (await ReadTimedAsync(job)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]) && await ReadDormantAsync(job) == source,
                        "the callback sees the unchanged source and exact attempt only after the armed pair commits");
                    return "deferred original";
                };
                var run = nextSink.RunDeferredAsync(grant, grant.Worker, nextAdapter, token);
                if (!run.IsCompleted) await next.RunAsync(token);
                var executed = await run.WaitAsync(token) ?? throw new InvalidOperationException("The live successor did not arm the exact grant.");
                var outcome = new JobFinished(JobKey, Json.Write("deferred original"), null);
                Check(executed.Grant.Attempt == grant.Attempt && executed.Grant.Job == grant.Job && executed.Grant.Origin == grant.Origin &&
                    executed.Grant.Slot == grant.Slot && executed.Grant.Deadline > 0 && next.EpochOf(0) > epoch &&
                    executed.Outcome == outcome && actor.Entries == 1, "the newer owner arms the original grant and delivers one callback result");
                Check(await nextStore.StageWorkerCompletionAsync(executed.Grant, executed.Outcome, token) == Stage.Staged,
                    "the refreshed grant stages the real callback result");
                var retained = TimeSpan.FromMinutes(2);
                var accepting = nextSink.AcceptStagedAsync(executed.Grant, retained, token);
                if (!accepting.IsCompleted) await next.RunAsync(token);
                Check(await accepting.WaitAsync(token) == ResultDisposition.Accepted, "the same owner accepts the staged result");
                var reference = await PhysicalReferenceAsync(grant);
                await DriveAsync(next, () => Task.FromResult(actor.Applied.ContainsKey(reference)));
                await next.ReleaseAsync(token);
                var coldStore = Store();
                var (cold, coldSink, coldAdapter) = await OpenOwnerAsync(coldStore, "after-deferred");
                await using var releaseCold = cold;
                var replay = coldSink.AcceptStagedAsync(executed.Grant, retained, token);
                if (!replay.IsCompleted) await cold.RunAsync(token);
                Check(await replay.WaitAsync(token) == ResultDisposition.AlreadyAccepted &&
                    await coldStore.ReadFirstRootAsync(Tenant, reference, token) is { Revision: 2, TerminalRevision: 2, State: { } state } &&
                    Json.Read<JobFinished>(state) == outcome && actor.Entries == 1 &&
                    (await ReadAssignmentsAsync()).Single(row => row.Actor == waiting.Actor).Deadline == waiting.Deadline,
                    "cold replay keeps the exact result and the awaited work keeps its original deadline");
                await VerifyRollbackAndLostReplyAsync(cold, coldSink, coldAdapter);
                await RequireIncompatibleRefusalAsync();
                return 0;

                async Task VerifyRollbackAndLostReplyAsync(Worker owned, QualifiedWorkerResults sink, ActorAdapter adapter)
                {
                    var rollback = new Identity(Tenant, jobs[1].Partition, jobs[1].Actor, jobs[1].Creation, JobKey, jobs[1].Generation);
                    var rollbackGrant = await GrantAsync(rollback, 0, TimeSpan.FromMinutes(1));
                    var before = (await ReadAssignmentsAsync()).Single(row => row.Actor == rollback.Actor);
                    var rollbackSource = await ReadDormantAsync(rollback);
                    observe.AbortDeferredArm = true;
                    await ObserveArmFailureAsync(owned, sink, adapter, rollbackGrant, Injected);
                    Check(!observe.AbortDeferredArm && await ReadDormantAsync(rollback) == rollbackSource &&
                        (await ReadAssignmentsAsync()).Single(row => row.Actor == rollback.Actor) == before &&
                        (await ReadTimedAsync(rollback)).Count == 0 && actor.Entries == 1,
                        "rollback of the first arm preserves the original lease and source and exposes no timer or callback");
                    await owned.ReleaseAsync(token);

                    var lost = new Identity(Tenant, jobs[2].Partition, jobs[2].Actor, jobs[2].Creation, JobKey, jobs[2].Generation);
                    var lostSource = await ReadDormantAsync(lost);
                    var armStore = Store();
                    var (arming, armSink, armAdapter) = await OpenOwnerAsync(armStore, "lost-arm");
                    await using var releaseArming = arming;
                    var old = await GrantAsync(lost, 0, TimeSpan.FromSeconds(1));
                    observe.LoseDeferredArmReply = true;
                    await ObserveArmFailureAsync(arming, armSink, armAdapter, old, LostAcknowledgement);
                    var armed = (await ReadAssignmentsAsync()).Single(row => row.Actor == lost.Actor);
                    Check(!observe.LoseDeferredArmReply && armed is { EnteredAt: not null, LeaseUntil: not null } &&
                        armed.Deadline - armed.EnteredAt == (long)DeferredProofBudget.TotalMilliseconds &&
                        armed.Slot == old.Slot && armed.Attempt == old.Attempt && actor.Entries == 1 &&
                        (await ReadTimedAsync(lost)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]) &&
                        await ReadDormantAsync(lost) == lostSource,
                        "lost arm acknowledgement leaves one committed deadline, the unchanged source and no callback");
                    await arming.ReleaseAsync(token);

                    var replacementStore = Store();
                    var (recovery, recoverySink, recoveryAdapter) = await OpenOwnerAsync(replacementStore, "recover-arm");
                    await using var releaseRecovery = recovery;
                    Check(await RunOnceAsync(recovery, recoverySink, recoveryAdapter, old) is null && actor.Entries == 1,
                        "a cold redelivery of the unacknowledged grant cannot start its spent entry");
                    await UntilClockAsync(armed.LeaseUntil!.Value);
                    Check(await store.TryExpireWorkerGrantAsync(old, token) && !await store.TryExpireWorkerGrantAsync(old, token),
                        "the exact expired lease can release its slot even when the arm acknowledgement was lost");
                    var replacement = await GrantAsync(lost, 1, TimeSpan.FromMinutes(1));
                    Check(replacement.Attempt != old.Attempt && replacement.Deadline == armed.Deadline &&
                        replacement.Job == old.Job && replacement.Origin == old.Origin && replacement.Slot == old.Slot,
                        "post-entry replacement preserves the already armed deadline, origin and job generation");
                    actor.QualifiedCallback = (call, _) =>
                    {
                        Check(call.Key == JobKey && call.Arguments == CallbackArguments && call.AttemptId == replacement.Attempt &&
                            call.AttemptNumber == 2 && call.Deadline == armed.Deadline,
                            "the replacement callback sees the original source and frozen deadline");
                        return ValueTask.FromResult<object?>("replacement result");
                    };
                    var recovered = await RunOnceAsync(recovery, recoverySink, recoveryAdapter, replacement);
                    Check(recovered?.Outcome == new JobFinished(JobKey, Json.Write("replacement result"), null) &&
                        recovered.Grant.Deadline == armed.Deadline && await ReadDormantAsync(lost) == lostSource &&
                        await RunOnceAsync(recovery, recoverySink, recoveryAdapter, replacement) is null && actor.Entries == 2,
                        "replacement enters once without moving the armed horizon and redelivery cannot repeat it");
                    Check(await replacementStore.StageWorkerCompletionAsync(recovered!.Grant, recovered.Outcome, token) == Stage.Staged,
                        "the replacement stages its actual completion against the original deadline");
                    var result = recoverySink.AcceptStagedAsync(recovered.Grant, retained, token);
                    if (!result.IsCompleted) await recovery.RunAsync(token);
                    Check(await result.WaitAsync(token) == ResultDisposition.Accepted &&
                        (await ReadAssignmentsAsync()).Single(row => row.Actor == rollback.Actor) == before,
                        "only the replacement settles and the rollback sibling keeps its lease-only reservation");
                }

                async Task ObserveArmFailureAsync(Worker owned, QualifiedWorkerResults sink, ActorAdapter adapter,
                    Grant attempt, string expected)
                {
                    try
                    {
                        await RunOnceAsync(owned, sink, adapter, attempt);
                        throw new InvalidOperationException("The deferred entry cut did not fire.");
                    }
                    catch (Exception error) when (error.ToString().Contains(expected, StringComparison.Ordinal)) { }
                }

                async Task<EfStore.DeferredWorkerOutcome?> RunOnceAsync(Worker owned, QualifiedWorkerResults sink,
                    ActorAdapter adapter, Grant attempt)
                {
                    var queued = sink.RunDeferredAsync(attempt, attempt.Worker, adapter, token);
                    if (!queued.IsCompleted) await owned.RunAsync(token);
                    return await queued.WaitAsync(token);
                }

                async Task<Grant> GrantAsync(Identity identity, int prior, TimeSpan lease) =>
                    await store.TryGrantDispatchedWorkerJobAsync(identity, prior, "deferred-worker", 2, lease, token) ??
                    throw new InvalidOperationException("The deferred grant could not reserve capacity.");

                async Task UntilClockAsync(long lower)
                {
                    while (await store.ReadRootTimedJobPublicationTimeAsync(token) <= lower)
                        await Task.Delay(20, token);
                }

                async Task<string> ReadDormantAsync(Identity identity)
                {
                    await using var db = Open();
                    return await db.Database.SqlQuery<string>($"""
                        SELECT "DeferredSource" AS "Value" FROM "FoundationWorkerAssignments"
                        WHERE "Tenant" = {identity.Tenant} AND "Partition" = {identity.Partition} AND "Actor" = {identity.Actor}
                            AND "Creation" = {identity.Creation} AND "Generation" = {identity.Generation}
                        """).SingleAsync(token);
                }

                async Task<List<string>> ReadTimedAsync(Identity identity)
                {
                    await using var db = Open();
                    return await db.Messages.Where(row => row.Target == identity.Actor && row.InboxScope == EfStore.RootTimedJobScope && !row.Done)
                        .OrderBy(row => row.Seq).Select(row => row.Kind).ToListAsync(token);
                }

                async Task<(Worker Owner, QualifiedWorkerResults Sink, ActorAdapter Adapter)> OpenOwnerAsync(EfStore backing, string name)
                {
                    ActorAdapter? adapter = null;
                    var owner = await TakeAsync(backing, name == "before-deferred" ? proxy : backing, name,
                        captureAdapter: value => adapter = value);
                    var sink = new QualifiedWorkerResults();
                    sink.Attach(backing, owner, new Watchdog(owner.Lease, message => throw new InvalidOperationException(message)),
                        partition => Check(partition == 0, "the owner endpoint signals the exact physical partition"));
                    return (owner, sink, adapter!);
                }
            }

            async Task<int> VerifyCompletionStagingAsync()
            {
                var receipt = TimeSpan.FromMinutes(2);
                var success = new JobFinished(JobKey, Json.Write("staged value"), null);
                var failure = new JobFinished(JobKey, null, "staged error");
                await using var first = await TakeAsync(store, store, "before-staging");
                var jobs = await CreateRetiredOriginAsync(first, "completion-origin");
                var workerStore = Store();
                var workerRoots = await BindCallbackStoreAsync(workerStore);
                var headers = workerStore.WorkerHeaders(workerRoots);
                var adapter = new ActorAdapter(headers, actor, workerStore.RootSelfIssuer,
                    rootJobHandle: workerStore.RootJobHandle, rootTimedJobClock: workerStore.ReadRootTimedJobPublicationTimeAsync);
                var queued = jobs.Select(job => new Identity(Tenant, job.Partition, job.Actor, job.Creation, JobKey, job.Generation)).ToArray();
                Task<Grant?> AssignAsync(Identity job, int priorAttempt, TimeSpan? lease = null) =>
                    workerStore.TryGrantDispatchedWorkerJobAsync(job, priorAttempt, "completion-worker", 2, lease ?? TimeSpan.FromMinutes(1), token);
                var a = await AssignAsync(queued[0], 0) ?? throw new InvalidOperationException("Missing first grant.");
                var b = await AssignAsync(queued[1], 0) ?? throw new InvalidOperationException("Missing sibling grant.");
                Check(a.Origin == b.Origin && a.Slot != b.Slot && await AssignAsync(queued[2], 0) is null,
                    "exact siblings fill capacity before either offers a completion");
                Check(await workerStore.StageWorkerCompletionAsync(a, success, token) == Stage.Refused,
                    "a grant without committed entry cannot stage a completion");
                var aReference = await PhysicalReferenceAsync(a);
                var bReference = await PhysicalReferenceAsync(b);
                actor.QualifiedCallback = async (job, _) =>
                {
                    var attempted = job.Actor.Id == aReference ? a : b;
                    var entry = (await ReadAssignmentsAsync()).Single(row => row.Actor == attempted.Job.Actor);
                    Check(job.Tenant == Tenant && job.Actor.Id == await PhysicalReferenceAsync(attempted) &&
                        job.Arguments == CallbackArguments && job.Key == attempted.Job.Key &&
                        job.AttemptId == attempted.Attempt && job.AttemptNumber == attempted.AttemptNumber &&
                        job.Deadline == attempted.Deadline && entry.EnteredAt is not null && entry.Attempt == job.AttemptId,
                        "the registered callback sees only its committed body, binding, attempt and deadline after entry commits");
                    if (job.Actor.Id == bReference) throw new InvalidOperationException(failure.Error);
                    Check(await ExecuteAsync(a) is null && actor.Entries == 1,
                        "redelivery is refused while the original callback is still running");
                    return "staged value";
                };
                var foreign = new ActorAdapter(headers, actor, store.RootSelfIssuer,
                    rootJobHandle: workerStore.RootJobHandle, rootTimedJobClock: workerStore.ReadRootTimedJobPublicationTimeAsync);
                var wrongModel = new ActorAdapter(headers, new FixtureActor(type: "another-model"), workerStore.RootSelfIssuer,
                    rootJobHandle: workerStore.RootJobHandle, rootTimedJobClock: workerStore.ReadRootTimedJobPublicationTimeAsync);
                Check(await workerStore.TryExecuteQualifiedWorkerJobAsync(a, a.Worker, foreign, token) is null &&
                    await workerStore.TryExecuteQualifiedWorkerJobAsync(a, a.Worker, wrongModel, token) is null &&
                    await workerStore.TryExecuteQualifiedWorkerJobAsync(a, "another-worker", adapter, token) is null &&
                    await ExecuteAsync(a with { Attempt = b.Attempt }) is null &&
                    await ExecuteAsync(a with { Origin = b.Origin with { Creation = b.Origin.Creation + 1 } }) is null &&
                    await ExecuteAsync(a with { Job = a.Job with { Creation = a.Job.Creation + 1 } }) is null &&
                    await ExecuteAsync(a with { Job = a.Job with { Generation = a.Job.Generation + 1 } }) is null &&
                    (await ReadAssignmentsAsync()).Where(row => row.Actor == a.Job.Actor || row.Actor == b.Job.Actor)
                        .All(row => row.EnteredAt is null) && actor.Entries == 0,
                    "wrong store binding, actor model, worker, grant, origin, actor creation and job generation do not spend a delivery");
                txProbe.AbortCommit = true;
                try
                {
                    await ExecuteAsync(a);
                    throw new InvalidOperationException("The callback entry transaction did not roll back.");
                }
                catch (Exception error) when (!txProbe.AbortCommit && error.ToString().Contains(Injected, StringComparison.Ordinal)) { }
                Check((await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor).EnteredAt is null && actor.Entries == 0,
                    "precommit rollback leaves the grant unspent and never calls the handler");
                var callbackSuccess = await ExecuteAsync(a);
                var callbackFailure = await ExecuteAsync(b);
                Check(callbackSuccess == success && callbackFailure == failure && actor.Entries == 2 &&
                    await ExecuteAsync(a) is null && await ExecuteAsync(b) is null,
                    "each committed entry invokes its callback once and returns the original success or error");
                Check(await workerStore.StageWorkerCompletionAsync(a with { Attempt = b.Attempt }, success, token) == Stage.Refused &&
                    await workerStore.StageWorkerCompletionAsync(a with { Origin = a.Origin with { Creation = 2 } }, success, token) == Stage.Refused,
                    "the entered grant must match both attempt and origin");
                txProbe.AbortCommit = true;
                try
                {
                    await workerStore.StageWorkerCompletionAsync(a, success, token);
                    throw new InvalidOperationException("The fixture's staging write did not roll back.");
                }
                catch (Exception error) when (!txProbe.AbortCommit && error.ToString().Contains(Injected, StringComparison.Ordinal)) { }
                var before = (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor);
                Check(await PendingAsync(a.Job) is null && before.Slot == a.Slot && before.ReceiptUntil is null &&
                    (await TimedRowsAsync(a)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                    "staging rollback preserves the pair and slot with no body or receipt");
                Check(await workerStore.StageWorkerCompletionAsync(a, callbackSuccess!, token) == Stage.Staged &&
                    await workerStore.StageWorkerCompletionAsync(b, callbackFailure!, token) == Stage.Staged &&
                    await workerStore.StageWorkerCompletionAsync(a, success, token) == Stage.AlreadyStaged &&
                    await workerStore.StageWorkerCompletionAsync(a, failure, token) == Stage.Refused &&
                    await AssignAsync(queued[2], 0) is null && actor.Applied.Count == 0,
                    "staging retains exact success and error without accepting either or releasing capacity");
                var epoch = first.EpochOf(0);
                var liveBinding = Bind(store, first);
                var page = await store.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 1, token);
                var second = await store.ReadStagedWorkerCompletionsAsync(Tenant, 0, page.Next, 1, token);
                var end = await store.ReadStagedWorkerCompletionsAsync(Tenant, 0, second.Next, 1, token);
                Check(page.Grants.SequenceEqual([a]) && page.Next == a.Job && second.Grants.SequenceEqual([b]) && second.Next == b.Job &&
                    end is { Grants.Length: 0, Next: null } &&
                    (await store.ReadStagedWorkerCompletionsAsync("other-tenant", 0, null, 1, token)).Grants.Length == 0,
                    "one-row pages recover both exact grants in scope without returning result bodies");
                Check(await AcceptAsync(first, liveBinding, a with { Attempt = b.Attempt }) == ResultDisposition.Refused &&
                    await AcceptAsync(first, liveBinding, a) == ResultDisposition.Accepted &&
                    (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor) is { Slot: null, ReceiptUntil: not null } &&
                    await PendingAsync(a.Job) is null && await PendingAsync(b.Job) is not null &&
                    (await TimedRowsAsync(b)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                    "fenced acceptance clears only the matched pending body, releases slot and preserves the sibling");
                await DriveAsync(first, () => Task.FromResult(actor.Applied.ContainsKey(aReference)));
                Check(first.EpochOf(0) == epoch && actor.Applied.Count == 1 && actor.Applied[aReference] == callbackSuccess,
                    "the same live owner accepts and applies the callback success through its original fence");
                await first.ReleaseAsync(token);

                var successorStore = Store();
                await using var successor = await TakeAsync(successorStore, successorStore, "after-staging");
                Check(successor.EpochOf(0) > epoch, "a fresh owner on the same store takes the next fence");
                var binding = Bind(successorStore, successor);
                var spare = await AssignAsync(queued[2], 0, TimeSpan.FromSeconds(6)) ?? throw new InvalidOperationException("Missing refill.");
                Check(spare.Slot == a.Slot && spare.Slot != b.Slot &&
                    await AcceptAsync(successor, binding, b) == ResultDisposition.Accepted,
                    "the queued sibling can use only the slot actually released");
                await DriveAsync(successor, () => Task.FromResult(actor.Applied.Count == 2));
                Check(actor.Applied[aReference] == callbackSuccess && actor.Applied[bReference] == callbackFailure &&
                    await AcceptAsync(successor, binding, a) == ResultDisposition.AlreadyAccepted &&
                    await workerStore.StageWorkerCompletionAsync(a, success, token) == Stage.AlreadyAccepted &&
                    await workerStore.StageWorkerCompletionAsync(a, failure, token) == Stage.Refused &&
                    await ExecuteAsync(a) is null && await ExecuteAsync(b) is null && actor.Entries == 2,
                    "the exact success and error each apply once and receipt replay cannot change the disposition");

                Check(await workerStore.TryEnterWorkerJobAsync(spare, token) is not null &&
                    await workerStore.StageWorkerCompletionAsync(spare, success, token) == Stage.Staged, "the refilled worker stages on entry");
                while (await successorStore.ReadRootTimedJobPublicationTimeAsync(token) <= spare.LeaseUntil) await Task.Delay(20, token);
                var expired = await successorStore.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 1, token);
                Check(expired.Grants.Length == 0 && expired.Next == spare.Job && await PendingAsync(spare.Job) is not null &&
                    await AcceptAsync(successor, binding, spare) == ResultDisposition.Refused &&
                    (await TimedRowsAsync(spare)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                    "an entirely expired page still advances, but acceptance cannot settle an expired grant");
                Check(await workerStore.TryExpireWorkerGrantAsync(spare, token) && await PendingAsync(spare.Job) is null &&
                    await AssignAsync(spare.Job, 0) is null, "expiry clears staged content and old delivery cannot acquire a replacement");
                var replacement = await AssignAsync(spare.Job, 1) ?? throw new InvalidOperationException("Missing authorized replacement.");
                Check(replacement.AttemptNumber == 2 && replacement.Attempt != spare.Attempt && replacement.Deadline == spare.Deadline &&
                    replacement.Job == spare.Job && await workerStore.TryEnterWorkerJobAsync(replacement, token) is not null &&
                    await workerStore.StageWorkerCompletionAsync(spare, success, token) == Stage.Refused &&
                    await workerStore.StageWorkerCompletionAsync(replacement, success, token) == Stage.Staged,
                    "the exact next occurrence keeps the logical job and deadline while the spent attempt stays refused");
                var target = new Contract.ActorRef(await PhysicalReferenceAsync(replacement));
                await using var cursorDb = Open();
                var cursor = postgres ? await pg.OpenJournalCursorAsync(token) : await SqliteRootAdmission.ReadSelectionCursorAsync(cursorDb, token);
                var selection = PostgresRootSelection.SealRunning(cursor, Tenant, target.Id);
                var terminate = postgres ? await new PostgresRootIngress(pg, Kind, (_, _) => true, (_, _) => true).SendAsync(bound,
                    new Contract.Target.Ref(target), "terminate-staged", Contract.Kinds.Terminate,
                    Json.Write(new Contract.OperatorCommand(selection)), cancellationToken: token)
                    : await sqlite.OperateAsync(Tenant, target, "terminate-staged", Contract.Kinds.Terminate, selection, null, null, token);
                Check(terminate.Outcome == Contract.AdmissionOutcome.Accepted, "ordinary Terminate is admitted for the exact staged actor");
                await DriveAsync(successor, async () => await successorStore.ReadFirstRootAsync(Tenant, target.Id, token) is { TerminalRevision: 2 });
                Check(await successorStore.ReadFirstRootAsync(Tenant, target.Id, token) is { Status: InstanceStatus.Cancelled, Revision: 2 } &&
                    (await ReadAssignmentsAsync()).All(row => row.Actor != replacement.Job.Actor) && (await TimedRowsAsync(replacement)).Length == 0 &&
                    await AcceptAsync(successor, binding, replacement) == ResultDisposition.Refused && actor.Applied.Count == 2,
                    "cancelled work leaves no body, grant, receipt or applied result");
                await successor.ReleaseAsync(token);

                var coldStore = Store();
                await using var cold = await TakeAsync(coldStore, coldStore, "after-completion");
                var coldBinding = Bind(coldStore, cold);
                var coldWorker = Store();
                var coldRoots = await BindCallbackStoreAsync(coldWorker);
                var coldAdapter = new ActorAdapter(coldWorker.WorkerHeaders(coldRoots), actor, coldWorker.RootSelfIssuer,
                    rootJobHandle: coldWorker.RootJobHandle, rootTimedJobClock: coldWorker.ReadRootTimedJobPublicationTimeAsync);
                Check(await AcceptAsync(cold, coldBinding, a) == ResultDisposition.AlreadyAccepted &&
                    await AcceptAsync(cold, coldBinding, b) == ResultDisposition.AlreadyAccepted &&
                    await AcceptAsync(cold, coldBinding, replacement) == ResultDisposition.Refused && actor.Applied.Count == 2 &&
                    await coldWorker.TryExecuteQualifiedWorkerJobAsync(a, a.Worker, coldAdapter, token) is null &&
                    await coldWorker.TryExecuteQualifiedWorkerJobAsync(b, b.Worker, coldAdapter, token) is null &&
                    await coldWorker.TryExecuteQualifiedWorkerJobAsync(spare, spare.Worker, coldAdapter, token) is null &&
                    await coldWorker.TryExecuteQualifiedWorkerJobAsync(replacement, replacement.Worker, coldAdapter, token) is null &&
                    actor.Entries == 2,
                    "cold receipt replay leaves both committed results and the cancellation unchanged");
                Check(await IsCommittedOutcomeAsync(a, aReference, callbackSuccess!) &&
                    await IsCommittedOutcomeAsync(b, bReference, callbackFailure!),
                    "both callback outcomes and terminal revision remain exact after cold receipt and delivery replay");
                await RequireIncompatibleRefusalAsync();
                return 0;

                async Task<bool> IsCommittedOutcomeAsync(Grant grant, string reference, JobFinished outcome) =>
                    await coldStore.ReadFirstRootAsync(Tenant, reference, token) is
                        { Status: InstanceStatus.Finished, Revision: 2, TerminalRevision: 2, State: { } state } root &&
                    root.Actor.Id == grant.Job.Actor && root.Actor.Creation == grant.Job.Creation &&
                    Json.Read<JobFinished>(state) == outcome && (await TimedRowsAsync(grant)).Length == 0;

                async Task<EfStore.WorkerRoots> BindCallbackStoreAsync(EfStore backing)
                {
                    await backing.EnableRootSelfSendsAsync(token);
                    await backing.EnableRootJobsAsync(token);
                    await backing.EnableRootChildrenAsync(token);
                    return postgres ? backing.BindWorkerNode(actor.Withholds) : backing.BindSqliteWorkerNode(actor.Withholds);
                }

                Task<JobFinished?> ExecuteAsync(Grant grant) =>
                    workerStore.TryExecuteQualifiedWorkerJobAsync(grant, grant.Worker, adapter, token);

                async Task<string?> PendingAsync(Identity job)
                {
                    await using var db = Open();
                    return await db.Database.SqlQuery<string?>($"""
                        SELECT "PendingResult" AS "Value" FROM "FoundationWorkerAssignments"
                        WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor}
                            AND "Creation" = {job.Creation} AND "Generation" = {job.Generation}
                        """).SingleOrDefaultAsync(token);
                }

                static QualifiedWorkerResults Bind(EfStore backing, Worker owner)
                {
                    var results = new QualifiedWorkerResults();
                    var watchdog = new Watchdog(owner.Lease, message => throw new InvalidOperationException(message));
                    results.Attach(backing, owner, watchdog, scope => Check(scope == 0, "staged result signals the owning partition"));
                    return results;
                }

                async Task<ResultDisposition> AcceptAsync(Worker owner, QualifiedWorkerResults sink, Grant grant)
                {
                    var reply = sink.AcceptStagedAsync(grant, receipt, token);
                    if (!reply.IsCompleted)
                    {
                        await owner.WokenAsync(null, token);
                        await owner.RunAsync(token);
                    }
                    return await reply.WaitAsync(token);
                }
            }

            async Task<int> VerifyCascadePageAsync(int count)
            {
                const string operation = "terminate-cascade";
                control.Write = (batch, ct) => store.CommitAsync(batch, ct);
                await using var owner = await TakeAsync(store, proxy, "cascade-owner");
                await using var read = Open();
                var parkAttached = cascadeCut?.StartsWith("park-attached", StringComparison.Ordinal) == true;
                Contract.ActorRef target;
                if (parkAttached)
                {
                    var outer = await StartAsync("outer-cascade", "cascade-outer");
                    await DriveAsync(owner, async () =>
                        ChildRegistry.Read((await store.ReadFirstRootAsync(Tenant, outer.Id, token))?.Children).Count == 1);
                    var outerRoot = (await store.ReadFirstRootAsync(Tenant, outer.Id, token))!;
                    var attachment = ChildRegistry.Read(outerRoot.Children).Single();
                    target = new(await read.Database.SqlQuery<string>($"""
                        SELECT "Reference" AS "Value" FROM "FoundationRootBirths"
                        WHERE "Actor" = {attachment.Id} AND "Tenant" = {Tenant} AND "Creation" = {attachment.Creation}
                        """).SingleAsync(token));
                    await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Status: InstanceStatus.Running });
                    var attached = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                    Check(attached.Parent == outerRoot.Actor.Id && attached.Actor == attachment, "ordinary attached child start produced its exact live identity");
                }
                else
                    target = await StartAsync("running-cascade", "cascade-parent");
                await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is not null);
                var stored = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                Check(stored is { Status: InstanceStatus.Running, Revision: 1, Children: null, Jobs: null, ParkAt: null },
                    "the parent was running before the ordinary loading turn");
                var loaded = await SendAsync("load-cascade", "load-cascade", Json.Write(new CascadeLoad(count, cascadeChildren, parkAttached)));
                Check(loaded.Outcome == Contract.AdmissionOutcome.Accepted, "ordinary load admitted");
                await DriveAsync(owner, async () => (await store.ReadFirstRootAsync(Tenant, target.Id, token))!.Revision > 1);
                var parent = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                var jobs = JobRegistry.Read(parent.Jobs);
                var children = ChildRegistry.Read(parent.Children);
                Check(parent is { Status: InstanceStatus.Running, ParkAt: null, Revision: 2 } &&
                    jobs.SequenceEqual(Enumerable.Range(0, count).Select(i => new JobRegistration($"page-job-{i:D4}", i))) &&
                    children.Count == cascadeChildren, "exact ordered job and child registries committed");
                List<Contract.ActorRef> childRefs = [];
                foreach (var child in children)
                {
                    childRefs.Add(new(await read.Database.SqlQuery<string>($"""
                        SELECT "Reference" AS "Value" FROM "FoundationRootBirths"
                        WHERE "Actor" = {child.Id} AND "Tenant" = {Tenant} AND "Creation" = {child.Creation}
                        """).SingleAsync(token)));
                    var childRef = childRefs[^1];
                    await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, childRef.Id, token) is { Status: InstanceStatus.Running });
                    var live = (await store.ReadFirstRootAsync(Tenant, childRef.Id, token))!;
                    Check(live.Parent == parent.Actor.Id && live.Actor == child, "exact child birth is running and bound to the parent");
                }
                var queued = await ReadOwnAssignmentsAsync();
                var rows = await TimedAsync(read);
                Check(queued.Length == count && queued.All(row => row.Actor == parent.Actor.Id && row.OriginActor == parent.Actor.Id && row.Slot is null) &&
                    rows.Length == 2 * count && rows.Chunk(2).Select((pair, i) =>
                        pair[0].Kind == Kinds.JobDeadline && pair[1].Kind == Kinds.Job && pair.All(row => row.JobGeneration == i)).All(matches => matches),
                    "actual provider has an exact queued assignment and ordered pair for each generation");
                var last = queued[^1];
                var grant = await store.TryGrantWorkerJobAsync(new(Tenant, last.Partition, last.Actor, last.Creation, jobs[^1].Key, last.Generation),
                    "tail-worker", 2, TimeSpan.FromMinutes(2), token);
                Check(grant is not null && await store.TryEnterWorkerJobAsync(grant, token) is not null,
                    "the final generation has actually entered before the parent ends");
                var entered = await ReadOwnAssignmentsAsync();

                if (parkAttached)
                    return await VerifyAttachedParkAsync();

                Contract.Admission admitted;
                if (authoredCascade)
                    admitted = await SendAsync(operation, "author-end", null);
                else
                {
                    var cursor = postgres ? await pg.OpenJournalCursorAsync(token) : await SqliteRootAdmission.ReadSelectionCursorAsync(read, token);
                    var selection = PostgresRootSelection.SealRunning(cursor, Tenant, target.Id);
                    admitted = postgres ? await new PostgresRootIngress(pg, Kind, (_, _) => true, (_, _) => true).SendAsync(bound, new Contract.Target.Ref(target),
                        operation, Contract.Kinds.Terminate, Json.Write(new Contract.OperatorCommand(selection)), cancellationToken: token)
                        : await sqlite.OperateAsync(Tenant, target, operation, Contract.Kinds.Terminate, selection, null, null, token);
                }
                Check(admitted.Outcome == Contract.AdmissionOutcome.Accepted, "selected end input was admitted");
                var acknowledged = new JobFinished(jobs[^1].Key, Json.Write("terminal-receipt"), null);
                if (cascadeCut is "retained" or "expired")
                {
                    var lifetime = TimeSpan.FromSeconds(cascadeCut == "retained" ? 45 : 1);
                    Check(await store.CommitWorkerJobResultAsync(grant!, acknowledged, owner.Fences.Single(), TimeSpan.FromSeconds(35),
                        lifetime, token) == ResultDisposition.Accepted, "the owner durably accepted the tail result after the end input was admitted");
                    var receipt = (await ReadAssignmentsAsync()).Single(row => row.Generation == last.Generation);
                    Check(receipt is { Slot: null, ReceiptUntil: not null }, "accepted result released its slot and retained the exact receipt");
                    if (cascadeCut == "expired")
                    {
                        while (await store.ReadRootTimedJobPublicationTimeAsync(token) < receipt.ReceiptUntil!.Value)
                            await Task.Delay(TimeSpan.FromMilliseconds(20), token);
                        Check(await store.ForgetExpiredWorkerResultAsync(grant!.Job, token), "only the expired receipt was removed");
                    }
                    rows = await TimedAsync(read);
                    entered = (await ReadAssignmentsAsync()).OrderBy(row => row.Generation).ToArray();
                    Check(rows.Single(row => row.JobGeneration == last.Generation).Kind == Kinds.JobFinished,
                        "the declared tail result remains physically pending before termination");
                }
                var firstJobs = Math.Min(1_000, count);
                var firstChildren = Math.Min(cascadeChildren, 1_000 - firstJobs);
                var hasNext = firstJobs + firstChildren < count + cascadeChildren;
                var firstFence = owner.Fences.Single();
                var reachedEnd = false;
                control.Write = async (batch, ct) =>
                {
                    try
                    {
                        var result = await store.CommitAsync(batch, ct);
                        if (!result.Landed || !batch.Turns.Any(turn => turn.Instance == parent.Actor.Id && turn.Row?.Status == InstanceStatus.Cancelled))
                            return result;
                        reachedEnd = true;
                        await CheckPhysicalPageAsync(firstJobs, firstChildren, hasNext);
                        return result;
                    }
                    catch (Exception error) { commitError = error; throw; }
                };
                await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Status: InstanceStatus.Cancelled });
                Check(reachedEnd && owner.Owns, "the terminal page committed under the original workflow owner");
                await owner.ReleaseAsync(token);
                var resumeStore = Store();
                var resumeProxy = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
                var resumeControl = (PostgresRootParkOpeningChecks.ObservedCommit)(object)resumeProxy;
                resumeControl.Store = resumeStore;
                resumeControl.Write = (batch, ct) => resumeStore.CommitAsync(batch, ct);
                var controls = new List<InboxKey>();
                var lost = false;
                var cutCommit = cascadeCut is "before" or "after";
                var corrupt = cascadeCut is "missing" or "miskeyed";
                if (corrupt)
                {
                    var affected = cascadeCut == "missing"
                        ? await read.Database.ExecuteSqlInterpolatedAsync($"""
                          DELETE FROM "FoundationWorkerAssignments"
                          WHERE "Tenant" = {Tenant} AND "Actor" = {parent.Actor.Id} AND "Generation" = {last.Generation}
                          """, token)
                        : await read.Database.ExecuteSqlInterpolatedAsync($"""
                          UPDATE "FoundationWorkerAssignments" SET "JobKey" = {DurableKeyJson.Write("unrelated")}
                          WHERE "Tenant" = {Tenant} AND "Actor" = {parent.Actor.Id} AND "Generation" = {last.Generation}
                          """, token);
                    Check(affected == 1, "negative fixture perturbed only the committed tail assignment");
                    entered = (await ReadAssignmentsAsync()).OrderBy(row => row.Generation).ToArray();
                }
                if (hasNext)
                {
                    var originalControl = await ControlAsync();
                    resumeControl.Write = async (batch, ct) =>
                    {
                        var continuation = batch.Turns.SelectMany(turn => turn.Consumed.Concat(turn.Done))
                            .SingleOrDefault(key => key.Id.StartsWith(EfStore.ChildCascadePrefix(target.Id), StringComparison.Ordinal));
                        if (continuation == default) return await resumeStore.CommitAsync(batch, ct);
                        controls.Add(continuation);
                        if (corrupt)
                        {
                            var refused = await resumeStore.CommitAsync(batch, ct);
                            Check(!refused.Landed, "the malformed assignment prevents cursor advance");
                            await CheckPhysicalPageAsync(firstJobs, firstChildren, true);
                            Check(await ControlAsync() == originalControl, "refusal leaves the exact original continuation");
                            return refused;
                        }
                        if (controls.Count != 1 || !cutCommit) return await resumeStore.CommitAsync(batch, ct);
                        if (cascadeCut == "before") txProbe.AbortCommit = true;
                        else txProbe.DropAcknowledgement = true;
                        try
                        {
                            _ = await resumeStore.CommitAsync(batch, ct);
                            throw new InvalidOperationException("The selected physical cut did not fire.");
                        }
                        catch (Exception error) when (error.ToString().Contains(cascadeCut == "before" ? Injected : LostAcknowledgement, StringComparison.Ordinal))
                        {
                            lost = true;
                            if (cascadeCut == "before")
                            {
                                await CheckPhysicalPageAsync(firstJobs, firstChildren, true);
                                Check(await ControlAsync() == originalControl, "rollback preserves the exact original continuation");
                            }
                            else
                                await CheckPhysicalPageAsync(count, cascadeChildren, false);
                            throw new StoreException(Failure.Unknown, "The fixture lost the continuation acknowledgement.");
                        }
                    };
                }
                long successorEpoch;
                await using (var resumed = await TakeAsync(resumeStore, resumeProxy, "cascade-successor",
                    lease: cutCommit ? TimeSpan.FromSeconds(5) : null))
                {
                    successorEpoch = resumed.EpochOf(0);
                    Check(successorEpoch > firstFence.Epoch, "new owner acquired a higher physical fence");
                    if (!cutCommit && !corrupt)
                        await DriveAsync(resumed, FinishedAsync);
                    else
                    {
                        while (resumed.Owns && !lost && (!corrupt || controls.Count == 0) && !await FinishedAsync())
                        {
                            await resumed.WokenAsync(null, token);
                            await resumed.RunAsync(token);
                            if (!lost) await Task.Delay(TimeSpan.FromMilliseconds(20), token);
                        }
                    }
                    if (cascadeCut is "retained" or "expired")
                        Check(await resumeStore.CommitWorkerJobResultAsync(grant!, acknowledged, resumed.Fences.Single(), TimeSpan.FromSeconds(35),
                            TimeSpan.FromSeconds(45), token) == (cascadeCut == "retained" ? ResultDisposition.AlreadyAccepted : ResultDisposition.Refused),
                            "the terminal receipt replay follows the original retention and never reapplies the result");
                }
                if (corrupt)
                {
                    Check(controls.Count == 1, "the exact protected continuation was attempted once");
                    await CheckPhysicalPageAsync(firstJobs, firstChildren, true);
                    return 0;
                }
                if (cutCommit)
                {
                    Check(lost && controls.Count == 1, "the physical continuation cut ran once");
                    var heldUntil = await read.Database.SqlQuery<long>($"""
                        SELECT coalesce(n."LeaseUntil", 0) AS "Value" FROM "Partitions" p
                        LEFT JOIN "Nodes" n ON n."Id" = p."Owner" WHERE p."Id" = 0
                        """).SingleAsync(token);
                    while (await store.ReadRootTimedJobPublicationTimeAsync(token) <= heldUntil)
                        await Task.Delay(TimeSpan.FromMilliseconds(20), token);
                    var replayStore = Store();
                    var replayProxy = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
                    var replayControl = (PostgresRootParkOpeningChecks.ObservedCommit)(object)replayProxy;
                    replayControl.Store = replayStore;
                    replayControl.Write = async (batch, ct) =>
                    {
                        controls.AddRange(batch.Turns.SelectMany(turn => turn.Consumed.Concat(turn.Done))
                            .Where(key => key.Id.StartsWith(EfStore.ChildCascadePrefix(target.Id), StringComparison.Ordinal)));
                        return await replayStore.CommitAsync(batch, ct);
                    };
                    await using var reopened = await TakeAsync(replayStore, replayProxy, "cascade-reopened");
                    Check(reopened.EpochOf(0) > successorEpoch, "recovery took a higher fence after the physical lease expired");
                    await DriveAsync(reopened, FinishedAsync);
                    Check(cascadeCut == "before" ? controls.Count == 2 && controls[0] == controls[1] : controls.Count == 1,
                        "the recovered owner retries only an unlanded control using its original identity");
                }
                Check(await FinishedAsync(), "the cascade ledger, grant rows and timed footprint are gone after durable completion");
                foreach (var child in childRefs)
                {
                    var image = await store.ReadFirstRootAsync(Tenant, child.Id, token);
                    Check(image is { Status: InstanceStatus.Cancelled, Revision: 2, TerminalRevision: 2 },
                        "each real child applied its exact terminate once");
                }
                var terminal = await store.ReadFirstRootAsync(Tenant, target.Id, token);
                Check(terminal is { Status: InstanceStatus.Cancelled, Revision: 3, TerminalRevision: 3, Jobs: null, Children: null, ParkAt: null },
                    "continuation does not reopen or revise the terminal parent");
                return 0;

                async Task<int> VerifyAttachedParkAsync()
                {
                    var firstFence = owner.Fences.Single();
                    var rollback = cascadeCut == "park-attached-rollback";
                    var retainReceipt = cascadeCut == "park-attached-receipt";
                    await DriveAsync(owner, async () => (await ReadAssignmentsAsync()).Any(row =>
                        row.OriginActor == parent.Actor.Id && row.OriginCreation == parent.Actor.Creation && row.Actor != parent.Actor.Id));
                    var carrier = (await ReadAssignmentsAsync()).Single(row => row.OriginActor == parent.Actor.Id && row.Actor != parent.Actor.Id);
                    var carrierIdentity = new Identity(Tenant, carrier.Partition, carrier.Actor, carrier.Creation, JobKey, carrier.Generation);
                    Check(carrier.Slot is null && await store.TryGrantWorkerJobAsync(carrierIdentity, "free-slot-probe", 1,
                        TimeSpan.FromMinutes(2), token) is null, "the entered job holds the final slot for the exact shared origin");

                    Check((await SendAsync("park-cascade", "park-cascade", null)).Outcome == Contract.AdmissionOutcome.Accepted,
                        "ordinary unrelated input was admitted to the attached actor");
                    await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { ParkAt: not null });
                    var parked = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                    var protectedRows = await ProtectedAsync();
                    Check(parked is { Status: InstanceStatus.Faulted, TerminalRevision: null, Revision: 3 } &&
                        parked.Jobs == parent.Jobs && parked.Children == parent.Children && (await TimedAsync(read)).SequenceEqual(rows) &&
                        (await ReadOwnAssignmentsAsync()).SequenceEqual(entered) && protectedRows.SequenceEqual(rows.Select(row => row.Id).Order(StringComparer.Ordinal)),
                        "ordinary Park keeps exact timed rows, protections and the entered grant");
                    var outcome = new JobFinished(jobs[^1].Key, "{\"ok\":true}", null);
                    if (retainReceipt)
                    {
                        var receipt = store.QueueWorkerJobResultAsync(owner, grant!, outcome, TimeSpan.FromSeconds(35), TimeSpan.FromMinutes(2), token);
                        await DriveAsync(owner, () => Task.FromResult(receipt.IsCompleted));
                        Check(await receipt == ResultDisposition.Accepted, "timely result exchanged while Park stays selected");
                        rows = await TimedAsync(read);
                        entered = await ReadOwnAssignmentsAsync();
                        protectedRows = await ProtectedAsync();
                        Check(rows.Count(row => row.JobGeneration == last.Generation && row.Kind == Kinds.JobFinished) == 1 &&
                            entered[^1] is { Slot: null, ReceiptUntil: not null } &&
                            protectedRows.SequenceEqual(rows.Select(row => row.Id).Order(StringComparer.Ordinal)),
                            "the result replaced its pair, transferred protection and kept the exact receipt");
                    }

                    var parkRevision = await read.Database.SqlQuery<long>($"""
                        SELECT "FoundationParkRevision" AS "Value" FROM "Instances" WHERE "Id" = {parent.Actor.Id}
                        """).SingleAsync(token);
                    var cursor = postgres ? await pg.OpenJournalCursorAsync(token) : await SqliteRootAdmission.ReadSelectionCursorAsync(read, token);
                    var selection = PostgresRootSelection.SealPark(cursor, Tenant, target.Id, parkRevision, parked.ParkAt!.Value);
                    var request = postgres
                        ? await new PostgresRootIngress(pg, Kind, (_, _) => true, (_, _) => true).SendAsync(bound, new Contract.Target.Ref(target),
                            operation, Contract.Kinds.Terminate, Json.Write(new Contract.OperatorCommand(selection)), cancellationToken: token)
                        : await sqlite.OperateAsync(Tenant, target, operation, Contract.Kinds.Terminate, selection, null, null, token);
                    Check(request.Outcome == Contract.AdmissionOutcome.Accepted, "selected parked Terminate was ordinarily admitted");

                    var firstJobs = Math.Min(count, CascadeProtocol.PageLimit);
                    var firstChildren = Math.Min(cascadeChildren, CascadeProtocol.PageLimit - firstJobs);
                    var hasNext = firstJobs + firstChildren < count + cascadeChildren;
                    var terminalRevision = parked.Revision + 1;
                    var rolledBack = false;
                    var opened = false;
                    var guardRefused = false;
                    if (parkProbe.Enabled)
                    {
                        Check(count == CascadeProtocol.PageLimit + 1 && hasNext, "guard perturbations use a single protected job after the first page");
                        parkProbe.Arm(target.Id, terminalRevision, parent.Actor.Id, rows.First(row => row.JobGeneration == last.Generation).Id);
                    }
                    Grant? refill = null;
                    control.Write = (batch, ct) => ObserveParkEndAsync(store, owner, batch, ct);
                    async ValueTask<Committed> ObserveParkEndAsync(EfStore backing, Worker writer, CommitBatch batch, CancellationToken ct)
                    {
                        if (!batch.Turns.Any(turn => turn.Instance == parent.Actor.Id &&
                            turn.FoundationRootOperator is not null && turn.Row?.Status == InstanceStatus.Cancelled))
                            return await backing.CommitAsync(batch, ct);
                        if (rollback && !rolledBack)
                        {
                            txProbe.AbortCommit = true;
                            try
                            {
                                await backing.CommitAsync(batch, ct);
                                throw new InvalidOperationException("The selected Parked terminal rollback did not fire.");
                            }
                            catch (Exception error) when (!txProbe.AbortCommit && error.ToString().Contains(Injected, StringComparison.Ordinal))
                            {
                                var restored = await store.ReadFirstRootAsync(Tenant, target.Id, token);
                                Check(restored is { TerminalRevision: null, Status: InstanceStatus.Faulted } && restored.ParkAt == parked.ParkAt &&
                                    restored.Revision == parked.Revision && restored.Jobs == parked.Jobs && restored.Children == parked.Children,
                                    "rollback keeps the original Park and both registries");
                                await CheckParkedPageAsync(0, 0, pending: false);
                                rolledBack = true;
                                throw;
                            }
                        }

                        Committed result;
                        try { result = await backing.CommitAsync(batch, ct); }
                        catch (StoreException error) when (parkProbe.Applied && IsOutcomeConstraint(error))
                        {
                            // Stop after the rejected physical transaction so a clean retry cannot hide the refusal.
                            guardRefused = true;
                            return new Committed(false, 0, []);
                        }
                        if (!result.Landed) return result;
                        opened = true;
                        Check(await store.ReadFirstRootAsync(Tenant, target.Id, token) is
                            { Status: InstanceStatus.Cancelled, ParkAt: null, Children: null, Jobs: null } terminal &&
                            terminal.Revision == terminalRevision && terminal.TerminalRevision == terminalRevision,
                            "the first bounded page commits exact terminal status");
                        await CheckParkedPageAsync(firstJobs, firstChildren, hasNext);
                        if (!retainReceipt)
                        {
                            var currentFence = await read.Database.SqlQuery<PartitionFence>($"""
                                SELECT "Id" AS "Partition", "Epoch", "Position" FROM "Partitions" WHERE "Id" = {grant!.Job.Partition}
                                """).SingleAsync(token);
                            Check(currentFence.Epoch == writer.EpochOf(currentFence.Partition) &&
                                await backing.CommitWorkerJobResultAsync(grant, outcome, currentFence, TimeSpan.FromSeconds(35),
                                    TimeSpan.FromMinutes(2), token) == ResultDisposition.Refused,
                                "late success with the current physical fence cannot resurrect the run");
                        }
                        Check(await store.TryRenewWorkerGrantAsync(grant!, TimeSpan.FromMinutes(2), token) is null,
                            "the terminal grant cannot renew");
                        await CheckParkedPageAsync(firstJobs, firstChildren, hasNext);
                        if (!retainReceipt && firstJobs == count)
                        {
                            refill = await store.TryGrantWorkerJobAsync(carrierIdentity, "free-slot-probe", 1, TimeSpan.FromMinutes(2), token);
                            Check(refill is { Slot: 1 } && refill.Origin == grant!.Origin, "a shared-origin peer refills the slot before descendant application");
                        }
                        else if (!retainReceipt)
                            Check(await store.TryGrantWorkerJobAsync(carrierIdentity, "free-slot-probe", 1, TimeSpan.FromMinutes(2), token) is null,
                                "the protected tail still holds the exact slot until its continuation discharges it");
                        return result;
                    }
                    if (parkProbe.Enabled)
                    {
                        try { await DriveAsync(owner, () => Task.FromResult(guardRefused || opened)); }
                        catch (InvalidOperationException) when (guardRefused && !opened && !owner.Owns) { }
                        Check(guardRefused && !opened, "the physical deferred outcome guard refused the perturbed commit");
                        var restored = await store.ReadFirstRootAsync(Tenant, target.Id, token);
                        Check(restored is { TerminalRevision: null, Status: InstanceStatus.Faulted } && restored.ParkAt == parked.ParkAt &&
                            restored.Revision == parked.Revision && restored.Jobs == parked.Jobs && restored.Children == parked.Children,
                            "guard rollback preserves the Park, revision, and both registries");
                        await CheckParkedPageAsync(0, 0, pending: false);
                        Check(await store.ReadFirstRootAsync(Tenant, childRefs.Single().Id, token) is { Status: InstanceStatus.Running, TerminalRevision: null },
                            "guard rollback leaves the exact descendant running");
                        return 0;
                    }
                    if (rollback)
                    {
                        try { await DriveAsync(owner, () => Task.FromResult(opened)); }
                        catch (StoreException error) when (rolledBack && !opened &&
                            error.ToString().Contains(Injected, StringComparison.Ordinal)) { }
                        catch (InvalidOperationException) when (rolledBack && !opened && !owner.Owns) { }
                        Check(rolledBack && !opened, "the operator transaction rolled back before a terminal checkpoint");
                        var heldUntil = await read.Database.SqlQuery<long>($"""
                            SELECT coalesce(n."LeaseUntil", 0) AS "Value" FROM "Partitions" p
                            LEFT JOIN "Nodes" n ON n."Id" = p."Owner" WHERE p."Id" = 0
                            """).SingleAsync(token);
                        while (await store.ReadRootTimedJobPublicationTimeAsync(token) <= heldUntil)
                            await Task.Delay(TimeSpan.FromMilliseconds(20), token);
                        var recovered = Store();
                        var recoveryProxy = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
                        var recoveryControl = (PostgresRootParkOpeningChecks.ObservedCommit)(object)recoveryProxy;
                        recoveryControl.Store = recovered;
                        await using var restoring = await TakeAsync(recovered, recoveryProxy, "parked-end-after-rollback");
                        recoveryControl.Write = (batch, ct) => ObserveParkEndAsync(recovered, restoring, batch, ct);
                        Check(restoring.EpochOf(0) > firstFence.Epoch, "fresh owner can replay the selected operator after rollback");
                        await DriveAsync(restoring, () => Task.FromResult(opened));
                    }
                    else
                    {
                        await DriveAsync(owner, () => Task.FromResult(opened));
                        await owner.ReleaseAsync(token);
                    }
                    await CheckParkedPageAsync(firstJobs, firstChildren, hasNext);

                    var successor = Store();
                    var successorProxy = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
                    var successorControl = (PostgresRootParkOpeningChecks.ObservedCommit)(object)successorProxy;
                    successorControl.Store = successor;
                    var finalPageCount = 0;
                    successorControl.Write = async (batch, ct) =>
                    {
                        var landed = await successor.CommitAsync(batch, ct);
                        if (landed.Landed && batch.Turns.SelectMany(turn => turn.Consumed.Concat(turn.Done))
                            .Any(key => key.Id.StartsWith(EfStore.ChildCascadePrefix(target.Id), StringComparison.Ordinal)))
                        {
                            Check(++finalPageCount == 1, "the one pending continuation commits once");
                            await CheckParkedPageAsync(count, cascadeChildren, pending: false);
                        }
                        return landed;
                    };
                    await using var reopened = await TakeAsync(successor, successorProxy, "parked-cascade-successor");
                    Check(reopened.EpochOf(0) > firstFence.Epoch, "fresh store binding took a higher fence before completing the cascade");
                    await DriveAsync(reopened, async () => (await LedgerAsync()).Length == 0 &&
                        await successor.ReadFirstRootAsync(Tenant, childRefs.Single().Id, token) is { Status: InstanceStatus.Cancelled });
                    await CheckParkedPageAsync(count, null, pending: false);
                    Check(finalPageCount == (hasNext ? 1 : 0), "cold owner applies only the pending continuation");
                    Check(await successor.ReadFirstRootAsync(Tenant, childRefs.Single().Id, token) is { Revision: 2, TerminalRevision: 2 } &&
                        await successor.ReadFirstRootAsync(Tenant, target.Id, token) is { Status: InstanceStatus.Cancelled } final &&
                        final.Revision == terminalRevision && final.TerminalRevision == terminalRevision,
                        "the actual descendant cancels once and the terminal parent never advances again");
                    if (!retainReceipt && refill is null)
                    {
                        refill = await successor.TryGrantWorkerJobAsync(carrierIdentity, "free-slot-probe", 1, TimeSpan.FromMinutes(2), token);
                        Check(refill is { Slot: 1 } && refill.Origin == grant!.Origin, "tail discharge made the original slot reusable");
                    }
                    if (retainReceipt)
                    {
                        var replay = successor.QueueWorkerJobResultAsync(reopened, grant!, outcome, TimeSpan.FromSeconds(35), TimeSpan.FromMinutes(2), token);
                        await DriveAsync(reopened, () => Task.FromResult(replay.IsCompleted));
                        Check(await replay == ResultDisposition.AlreadyAccepted, "cold replay uses the same accepted receipt without application");
                    }
                    return 0;

                    async Task CheckParkedPageAsync(int settledJobs, int? sentChildren, bool pending)
                    {
                        var page = await LedgerAsync();
                        Check(page.Length == (pending ? 1 : 0) && (!pending || page[0] == new CascadeLedger(terminalRevision, CascadeProtocol.PageLimit)),
                            "exact jobs-first continuation and cursor");
                        var live = rows.Where(row => row.JobGeneration >= settledJobs).ToArray();
                        Check((await TimedAsync(read)).SequenceEqual(live) &&
                            (await ProtectedAsync()).SequenceEqual(live.Select(row => row.Id).Order(StringComparer.Ordinal)) &&
                            (await ReadOwnAssignmentsAsync()).SequenceEqual(entered.Where(row => row.Generation >= settledJobs || row.ReceiptUntil is not null)),
                            $"exact protected timed and assignment suffix after {settledJobs} logical jobs");
                        if (sentChildren is { } sent)
                        {
                            var dispatched = await read.Database.SqlQuery<string>($"""
                                SELECT "Target" AS "Value" FROM "Messages"
                                WHERE "Sender" = {parent.Actor.Id} AND "Kind" = {Kinds.Terminate} ORDER BY "Seq"
                                """).ToArrayAsync(token);
                            Check(dispatched.SequenceEqual(children.Take(sent).Select(child => child.Id)), "exact ordered descendant commands");
                        }
                    }

                    async Task<string[]> ProtectedAsync() => (await read.Database.SqlQuery<string>($"""
                        SELECT "Id" AS "Value" FROM "FoundationProtectedTimedJobs" WHERE "Actor" = {parent.Actor.Id}
                        """).ToArrayAsync(token)).Order(StringComparer.Ordinal).ToArray();
                }

                async Task<AdmissionRow[]> ReadOwnAssignmentsAsync() => (await ReadAssignmentsAsync()).Where(row => !parkAttached || row.Actor == parent.Actor.Id)
                    .OrderBy(row => row.Generation).ToArray();

                Task<Contract.Admission> SendAsync(string id, string kind, string? payload) => postgres
                    ? new PostgresRootIngress(pg, Kind, (_, _) => true, (_, _) => true).SendAsync(bound, new Contract.Target.Ref(target), id, kind, payload, cancellationToken: token).AsTask()
                    : sqlite.SendAsync(Tenant, target, id, kind, payload, null, null, token);

                async Task<bool> FinishedAsync()
                {
                    if ((await LedgerAsync()).Length != 0 || (await TimedAsync(read)).Length != 0 || (await ReadAssignmentsAsync()).Any(row => row.ReceiptUntil is null)) return false;
                    foreach (var child in childRefs)
                        if (await store.ReadFirstRootAsync(Tenant, child.Id, token) is not { Status: InstanceStatus.Cancelled }) return false;
                    return true;
                }

                async Task CheckPhysicalPageAsync(int settledJobs, int sentChildren, bool pending)
                {
                    await using var independent = Open();
                    var ledger = await LedgerAsync();
                    Check(ledger.Length == (pending ? 1 : 0) &&
                        (!pending || ledger[0] is { Revision: 3, Cursor: 1000 }),
                        "exact durable page boundary and continuation ledger");
                    var live = await TimedAsync(independent);
                    Check(live.SequenceEqual(rows.Where(row => row.JobGeneration >= settledJobs)) &&
                        (await ReadAssignmentsAsync()).OrderBy(row => row.Generation)
                            .SequenceEqual(entered.Where(row => row.Generation >= settledJobs || row.ReceiptUntil is not null)),
                        $"exact timed pair and assignment suffix retained after {settledJobs} jobs");
                    var dispatched = await independent.Database.SqlQuery<string>($"""
                        SELECT "Target" AS "Value" FROM "Messages"
                        WHERE "Sender" = {parent.Actor.Id} AND "Kind" = {Kinds.Terminate} ORDER BY "Seq"
                        """).ToArrayAsync(token);
                    Check(dispatched.SequenceEqual(children.Take(sentChildren).Select(child => child.Id)),
                        $"exact {sentChildren} ordered child commands, after the current page's job discharges");
                    if (pending)
                    {
                        var control = await ControlAsync();
                        Check(control.EndsWith("/child/cascade/3.1000", StringComparison.Ordinal), "one exact private successor control");
                    }
                }

                Task<TimedRow[]> TimedAsync(KernelDb db) => db.Database.SqlQuery<TimedRow>($"""
                    SELECT "Id", "Kind", "Seq", "Due", "JobGeneration", "Payload" FROM "Messages"
                    WHERE "Target" = {parent.Actor.Id} AND "InboxScope" = {EfStore.RootTimedJobScope} AND NOT "Done" ORDER BY "Seq"
                    """).ToArrayAsync(token);
                Task<CascadeLedger[]> LedgerAsync() => read.Database.SqlQuery<CascadeLedger>($"""
                    SELECT "Revision", "Cursor" FROM "FoundationRootChildCascades" WHERE "Reference" = {target.Id}
                    """).ToArrayAsync(token);
                Task<string> ControlAsync() => read.Database.SqlQuery<string>($"""
                    SELECT "Id" AS "Value" FROM "Messages"
                    WHERE "Target" = {parent.Actor.Id} AND "Kind" = {Kinds.Cascade} AND NOT "Done"
                    """).SingleAsync(token);
            }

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

            if (renewal)
            {
                await using var renewOwner = await TakeAsync(store, store, "worker-grant-renewal");
                await VerifyRenewalAsync(renewOwner);
                if (postgres) await VerifySuspendedExpiryAsync(renewOwner, entered: true, verifyRenewal: true);
                return 0;
            }

            if (liveOwner)
            {
                var elapsed = Stopwatch.StartNew();
                long shift = 0;
                long Monotonic() => checked(elapsed.ElapsedMilliseconds + Interlocked.Read(ref shift));
                await using var testOwner = await TakeAsync(store, proxy, "live-owner", Monotonic, () =>
                {
                    var arrival = atIdleCutoff;
                    atIdleCutoff = null;
                    arrival?.Invoke();
                });
                await DriveAsync(testOwner, async () => (await ReadAssignmentsAsync()).Length == 1);
                await VerifyLiveOwnerAsync(testOwner, Monotonic, () => Interlocked.Add(ref shift, 36_000));
                return 0;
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
                StoreFormat[] priors = deferredBudget ? [StoreFormat.RootWorkerAssignmentsQualification] :
                    [StoreFormat.RootFailedDeliveryRecovery, StoreFormat.RootParkedTimedJobsQualification];
                foreach (var prior in priors)
                {
                    KernelDb OpenPrior() => postgres ? prior == StoreFormat.RootFailedDeliveryRecovery
                            ? KernelDb.ForPostgresRootShipped(options.Options, eventHost)
                            : prior == StoreFormat.RootWorkerAssignmentsQualification
                                ? KernelDb.ForPostgresWorkerAssignmentsQualification(options.Options, eventHost)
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

            async Task VerifyLiveOwnerAsync(Worker owner, Func<long> monotonic, Action expireLocalLease)
            {
                foreach (var scenario in new[] { "live-poll", "late-poll", "lost-reply", "idle-before-pass", "idle-at-cutoff", "same-worker-retake", "leaving-owner" })
                {
                    var target = await StartAsync("live-owner-" + scenario, DeadlineFixture);
                    await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: 1 });
                    var root = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                    var rows = (await ReadAssignmentsAsync()).Where(job => job.Actor == root.Actor.Id).OrderBy(job => job.Generation).ToArray();
                    Identity Job(int index, string key) => new(Tenant, rows[index].Partition, root.Actor.Id, root.Actor.Creation, key, rows[index].Generation);
                    var job = Job(0, JobKey);
                    var sibling = Job(1, SiblingJob);
                    var queued = Job(2, QueuedJob);
                    async Task<Grant?> Assign(Identity identity, string name) => await store.TryGrantWorkerJobAsync(identity, name, 2, TimeSpan.FromMinutes(1), token);
                    var grant = await Assign(job, "active") ?? throw new InvalidOperationException("Missing grant A.");
                    var other = await Assign(sibling, "sibling") ?? throw new InvalidOperationException("Missing grant B.");
                    Check(await store.TryEnterWorkerJobAsync(grant, token) is not null && await store.TryEnterWorkerJobAsync(other, token) is not null &&
                        await Assign(queued, "queued") is null, $"{scenario}: two exact entered grants hold the two slots");
                    var outcome = new JobFinished(JobKey, Json.Write("worker value"), null);
                    Task<ResultDisposition> QueueAsync(Worker writer, Grant attempt) => store.QueueWorkerJobResultAsync(writer, attempt, outcome,
                        TimeSpan.FromSeconds(35), TimeSpan.FromSeconds(30), token);
                    var fence = owner.Fences.Single();
                    var ticketKey = InboxKey.Ticket(job.Actor, job.Key, job.Creation, job.Generation);
                    var timerKey = RootJobTicket.Deadline(job.Actor, job.Key, job.Generation, grant.Deadline).InboxKey;
                    var siblingTicket = InboxKey.Ticket(sibling.Actor, sibling.Key, sibling.Creation, sibling.Generation);
                    await owner.PollAsync(token);
                    Check(owner.Messages.Any(item => item.Id == ticketKey) && owner.Messages.Any(item => item.Id == timerKey) &&
                        owner.Messages.Any(item => item.Id == siblingTicket), $"{scenario}: the original pair and sibling are in the live owner cache");

                    if (scenario == "same-worker-retake")
                    {
                        var stale = QueueAsync(owner, grant);
                        Check(!stale.IsCompleted, "the first submission captures the original owner epoch before release");
                        await owner.ReleaseAsync(token);
                        Check(await QueueAsync(owner, grant) == ResultDisposition.Refused,
                            "release withdraws admission while this Worker owns no scope");
                        Check(await owner.GainAsync(job.Partition, token) && owner.Epoch > fence.Epoch &&
                            await stale == ResultDisposition.Refused &&
                            (await ReadTimedJobAsync(job)).Select(row => row.Kind).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                            "the same Worker takes a new epoch without accepting its previously queued result");
                        var fresh = QueueAsync(owner, grant);
                        await owner.RunAsync(token);
                        Check(await fresh == ResultDisposition.Accepted, "a new submission can use the same durable attempt under the new owner epoch");
                        await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: 2 });
                        Check(actor.AppliedDeadline[target.Id] == outcome && (await ReadTimedJobAsync(job)).Length == 0,
                            "the new epoch applies exactly one result without re-entering the worker");
                        continue;
                    }

                    if (scenario == "leaving-owner")
                    {
                        var late = QueueAsync(owner, grant);
                        await owner.ReleaseAsync(token);
                        Check(await late == ResultDisposition.Refused && !owner.Owns &&
                            (await ReadTimedJobAsync(job)).Select(row => row.Kind).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                            "a result queued on the departing owner finishes without writing or hanging");
                        var successorStore = Store();
                        var successorProxy = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
                        var successorControl = (PostgresRootParkOpeningChecks.ObservedCommit)(object)successorProxy;
                        successorControl.Store = successorStore;
                        successorControl.Write = (batch, ct) => successorStore.CommitAsync(batch, ct);
                        await using var successor = await TakeAsync(successorStore, successorProxy, "live-successor", monotonic);
                        Check(await QueueAsync(successor, grant) == ResultDisposition.Refused &&
                            (await ReadTimedJobAsync(job)).Select(row => row.Kind).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                            "the former backing store cannot submit through a new owner with a different provider binding");
                        var afterTransfer = successorStore.QueueWorkerJobResultAsync(successor, grant, outcome,
                            TimeSpan.FromSeconds(35), TimeSpan.FromSeconds(30), token);
                        await successor.RunAsync(token);
                        Check(await afterTransfer == ResultDisposition.Accepted && successor.Epoch > fence.Epoch &&
                            (await ReadTimedJobAsync(job)) is [{ Kind: Kinds.JobFinished }] && !actor.AppliedDeadline.ContainsKey(target.Id),
                            "the same healthy grant commits under the successor's actual fence before application");
                        await DriveAsync(successor, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: > 1 });
                        Check(actor.AppliedDeadline[target.Id] == outcome, "the successor applies the original worker value once");
                        await VerifyHeldPassExpiryAsync(successor, successorStore, successorControl, expireLocalLease);
                        await successor.ReleaseAsync(token);
                        await VerifySettlementEntryExpiryAsync();
                        return;
                    }

                    if (scenario == "live-poll")
                    {
                        var refused = QueueAsync(owner, grant with { Attempt = "stale-attempt" });
                        await owner.RunAsync(token);
                        Check(await refused == ResultDisposition.Refused && owner.Epoch == fence.Epoch &&
                            owner.Messages.Any(item => item.Id == ticketKey) && owner.Messages.Any(item => item.Id == timerKey),
                            "a definite stale-attempt refusal leaves the live owner and its exact cached pair intact");
                    }

                    if (scenario is "idle-before-pass" or "idle-at-cutoff")
                    {
                        await VerifyIdlePassAsync(owner, target, grant, outcome, scenario == "idle-at-cutoff");
                        continue;
                    }

                    var peer = await StartAsync("peer-" + scenario, "live-owner-peer");
                    var pageRead = new TaskCompletionSource<Polled>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var releasePage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    control.Poll = async (partition, epoch, horizon, limit, ct) =>
                    {
                        var page = await store.PollAsync(partition, epoch, horizon, limit, ct);
                        control.Poll = null;
                        pageRead.SetResult(page);
                        await releasePage.Task.WaitAsync(ct);
                        return page;
                    };
                    await owner.WokenAsync(null, token);
                    var pass = owner.RunAsync(token).AsTask();
                    Task<ResultDisposition> reply;
                    try
                    {
                        var oldPage = await pageRead.Task.WaitAsync(token);
                        Check(oldPage.Messages.Any(item => item.Message.Start?.Definition == "live-owner-peer") &&
                            oldPage.Messages.All(item => !item.Message.FoundationJobResult || item.Message.Target.Id != job.Actor),
                            $"{scenario}: the physical pre-acceptance page contains unrelated work and no result for A");
                        reply = QueueAsync(owner, grant);
                        Check(!reply.IsCompleted && (await ReadTimedJobAsync(job)).Select(row => row.Kind).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                            $"{scenario}: the in-flight poll prevents acceptance and preserves the old durable pair");
                        if (scenario == "late-poll") await WaitUntilDeadlineAsync();
                        if (scenario == "lost-reply") observe.LoseResultAcknowledgement = true;
                    }
                    finally { releasePage.TrySetResult(); }
                    await pass;

                    if (scenario == "lost-reply")
                    {
                        try
                        {
                            await reply;
                            throw new InvalidOperationException("Expected the caller to lose the acknowledgement after commit.");
                        }
                        catch (Exception error) when (error.ToString().Contains(LostAcknowledgement, StringComparison.Ordinal)) { }
                        Check(!owner.Owns && (await ReadTimedJobAsync(job)) is [{ Kind: Kinds.JobFinished } recorded] &&
                            Json.Read<JobFinished>(recorded.Payload) == outcome && !actor.AppliedDeadline.ContainsKey(target.Id),
                            "the ambiguous acknowledgement leaves the committed result available for another owner");
                        Check(await new DurableHost([owner]).ActivateAsync(0, token) == owner && owner.Epoch > fence.Epoch,
                            "normal activation takes a new fence after the uncertain commit outcome");
                        var replay = QueueAsync(owner, grant);
                        await owner.RunAsync(token);
                        Check(await replay == ResultDisposition.AlreadyAccepted, "exact replay acknowledges the original committed value");
                    }
                    else if (scenario == "late-poll")
                    {
                        Check(await reply == ResultDisposition.Refused && owner.Owns && owner.Epoch == fence.Epoch,
                            "a poll held past the deadline leaves the true timeout eligible and refuses the late worker value");
                    }
                    else
                    {
                        Check(await reply == ResultDisposition.Accepted && owner.Epoch == fence.Epoch &&
                            (await ReadTimedJobAsync(job)) is [{ Kind: Kinds.JobFinished } recorded] && Json.Read<JobFinished>(recorded.Payload) == outcome &&
                            !owner.Messages.Any(item => item.Id == ticketKey || item.Id == timerKey) && owner.Messages.Any(item => item.Id == siblingTicket),
                            "the live owner accepts before the deadline and forgets the exact pair while keeping its cached sibling");
                        Check(await Assign(queued, "refill") is { Slot: 1 }, "the committed acceptance already frees capacity before application");
                        await WaitUntilDeadlineAsync();
                    }
                    await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: > 1 } &&
                        await store.ReadFirstRootAsync(Tenant, peer.Id, token) is { Status: InstanceStatus.Finished });
                    Check(actor.AppliedDeadline[target.Id] == (scenario == "late-poll" ? new(JobKey, null, "timeout") : outcome) &&
                        (await ReadTimedJobAsync(job)).Length == 0 &&
                        (await ReadAssignmentsAsync()).Single(row => row.Actor == sibling.Actor && row.Generation == sibling.Generation).Attempt == other.Attempt &&
                        (scenario == "lost-reply" || owner.Epoch == fence.Epoch),
                        $"{scenario}: exactly one original value applies, and the sibling and pre-acceptance peer make progress");

                    async Task WaitUntilDeadlineAsync()
                    {
                        while (await store.ReadRootTimedJobPublicationTimeAsync(token) < grant.Deadline) await Task.Delay(20, token);
                    }
                }
            }

            async Task VerifyIdlePassAsync(Worker owner, Contract.ActorRef target, Grant grant, JobFinished outcome, bool afterIntake)
            {
                TimeSpan? idle = TimeSpan.Zero;
                for (var pass = 0; pass < 6 && idle == TimeSpan.Zero; pass++) idle = await owner.RunAsync(token);
                Check(idle > TimeSpan.Zero && owner.Owns, "the owned pass is idle before result arrival");
                var epoch = owner.Epoch;
                Task<ResultDisposition>? response = null;
                void Submit() => response = store.QueueWorkerJobResultAsync(owner, grant, outcome,
                    TimeSpan.FromSeconds(35), TimeSpan.FromSeconds(30), token);
                if (afterIntake) atIdleCutoff = Submit;
                else Submit();
                var hint = await owner.RunAsync(token);
                Check(response is not null && atIdleCutoff is null && hint == TimeSpan.Zero &&
                    await store.ReadRootTimedJobPublicationTimeAsync(token) < grant.Deadline,
                    afterIntake ? "an arrival at the idle cutoff requests an immediate next pass" :
                        "a queued result before the idle pass also requests an immediate next pass");
                for (var pass = 0; pass < 8 && !actor.AppliedDeadline.ContainsKey(target.Id); pass++)
                {
                    Check(hint == TimeSpan.Zero, "no extra wake is required before the result applies");
                    hint = await owner.RunAsync(token);
                }
                Check(await response! == ResultDisposition.Accepted && actor.AppliedDeadline[target.Id] == outcome && owner.Epoch == epoch,
                    "the next passes apply the timely idle result once on the same live owner");
            }

            async Task VerifyHeldPassExpiryAsync(Worker owner, EfStore backing, PostgresRootParkOpeningChecks.ObservedCommit calls, Action expireLocalLease)
            {
                var target = await StartAsync("held-pass-lease-expiry", DeadlineFixture);
                await DriveAsync(owner, async () => await backing.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: 1 });
                var root = (await backing.ReadFirstRootAsync(Tenant, target.Id, token))!;
                var row = (await ReadAssignmentsAsync()).Single(job => job.Actor == root.Actor.Id && job.Generation == 0);
                var identity = new Identity(Tenant, row.Partition, row.Actor, row.Creation, JobKey, row.Generation);
                var grant = await backing.TryGrantWorkerJobAsync(identity, "held-pass-worker", 2, TimeSpan.FromMinutes(1), token) ??
                    throw new InvalidOperationException("Missing grant for held pass expiry.");
                Check(await backing.TryEnterWorkerJobAsync(grant, token) is not null, "the held pass starts with an entered worker grant");
                var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                calls.Poll = async (partition, epoch, horizon, limit, ct) =>
                {
                    var page = await backing.PollAsync(partition, epoch, horizon, limit, ct);
                    calls.Poll = null;
                    read.SetResult();
                    await resume.Task.WaitAsync(ct);
                    return page;
                };
                Task<ResultDisposition> QueueAsync() => backing.QueueWorkerJobResultAsync(owner, grant,
                    new JobFinished(JobKey, Json.Write("held pass"), null), TimeSpan.FromSeconds(35), TimeSpan.FromSeconds(30), token);
                await owner.WokenAsync(null, token);
                var pass = owner.RunAsync(token).AsTask();
                Task<ResultDisposition> pending;
                try
                {
                    await read.Task.WaitAsync(token);
                    var epoch = owner.Epoch;
                    var cached = owner.Messages.Select(item => item.Id).ToHashSet();
                    pending = QueueAsync();
                    expireLocalLease();
                    Check(await QueueAsync() == ResultDisposition.Refused && owner.Epoch == epoch && cached.SetEquals(owner.Messages.Select(item => item.Id)) &&
                        !pending.IsCompleted && (await ReadTimedJobAsync(identity)).Select(row => row.Kind).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                        "off-turn lease expiry refuses promptly without resetting the held pass, clearing its cache or writing a result");
                }
                finally { resume.TrySetResult(); }
                await pass;
                Check(await pending == ResultDisposition.Refused && !owner.Owns &&
                    (await ReadTimedJobAsync(identity)).Select(row => row.Kind).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                    "the writer resets after the held pass returns and completes the queued request without settlement");
            }

            async Task VerifySettlementEntryExpiryAsync()
            {
                const string node = "settlement-entry-lease";
                var elapsed = Stopwatch.StartNew();
                var accepting = typeof(Worker).GetField("_acceptingWorkerResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Worker? writer = null;
                long? shift = null;
                // Move only the local clock at the first lease sample after dequeue, while the physical lease is still valid.
                long Monotonic()
                {
                    if (writer is not null && accepting.GetValue(writer) is not null) shift ??= 36_000;
                    return elapsed.ElapsedMilliseconds + (shift ?? 0);
                }

                var backing = Store();
                await using var owner = await TakeAsync(backing, backing, node, Monotonic);
                writer = owner;
                var target = await StartAsync(node, BoundWakeLongFixture);
                await DriveAsync(owner, async () => await backing.ReadFirstRootAsync(Tenant, target.Id, token) is { Revision: 1 });
                var root = (await backing.ReadFirstRootAsync(Tenant, target.Id, token))!;
                var before = (await ReadAssignmentsAsync()).Single(row => row.Actor == root.Actor.Id && row.Generation == 0);
                var identity = new Identity(Tenant, before.Partition, before.Actor, before.Creation, JobKey, before.Generation);
                var grant = await backing.TryGrantWorkerJobAsync(identity, node, 2, TimeSpan.FromMinutes(1), token) ??
                    throw new InvalidOperationException("Missing grant for settlement-entry lease expiry.");
                Check(await backing.TryEnterWorkerJobAsync(grant, token) is not null, "settlement-entry check starts with an entered worker grant");
                before = (await ReadAssignmentsAsync()).Single(row => row.Actor == root.Actor.Id && row.Generation == 0);
                var fence = owner.Fences.Single();
                var pending = backing.QueueWorkerJobResultAsync(owner, grant, new JobFinished(JobKey, Json.Write("lease boundary"), null),
                    TimeSpan.FromSeconds(35), TimeSpan.FromSeconds(30), token);
                Check(!pending.IsCompleted && shift is null, "a live authority queues the result before the clock moves");
                await owner.RunAsync(token);

                await using var db = Open();
                var partition = await db.Partitions.AsNoTracking().SingleAsync(row => row.Id == fence.Partition, token);
                var lease = await db.Nodes.AsNoTracking().SingleAsync(row => row.Id == node, token);
                var now = await backing.ReadRootTimedJobPublicationTimeAsync(token);
                Check(shift is not null && partition.Owner == node && partition.Epoch == fence.Epoch &&
                    now < lease.LeaseUntil && now < grant.Deadline,
                    "the local lease expires after dequeue with the physical owner epoch and deadline still valid");
                ResultDisposition? result = null;
                string reply;
                try
                {
                    result = await pending.WaitAsync(token);
                    reply = result.ToString()!;
                }
                catch (StoreException error) { reply = error.Failure.ToString(); }

                var after = (await ReadAssignmentsAsync()).Single(row => row.Actor == root.Actor.Id && row.Generation == 0);
                var rows = (await ReadTimedJobAsync(identity)).Select(row => row.Kind).ToArray();
                var revision = (await backing.ReadFirstRootAsync(Tenant, target.Id, token))?.Revision;
                Check(result == ResultDisposition.Refused && after == before && rows.SequenceEqual([Kinds.JobDeadline, Kinds.Job]) &&
                    revision == 1 && !actor.AppliedDeadline.ContainsKey(target.Id),
                    $"settlement refuses before physical entry (reply={reply}, receipt={after.ReceiptUntil is not null}, rows={string.Join(",", rows)}, revision={revision})");
            }

            async Task VerifyRenewalAsync(Worker owner)
            {
                var jobs = await CreateRetiredOriginAsync(owner, "renewal");
                var a = await OpenGrantAsync(jobs[0], TimeSpan.FromSeconds(10));
                var b = await AssignAsync(jobs[1], "renewal-sibling") ?? throw new InvalidOperationException("Missing B.");
                var extension = TimeSpan.FromSeconds(45);

                Task<Grant?> RenewAsync(Grant grant, TimeSpan duration) => store.TryRenewWorkerGrantAsync(grant, duration, token);
                async Task<AdmissionRow> RowAsync(Grant grant) => (await ReadAssignmentsAsync()).Single(row => row.Actor == grant.Job.Actor);
                async Task WaitForLeaseAsync(Grant grant)
                {
                    while (await store.ReadRootTimedJobPublicationTimeAsync(token) < grant.LeaseUntil)
                        await Task.Delay(20, token);
                }

                Check(await RenewAsync(a, extension) is null && (await RowAsync(a)).EnteredAt is null,
                    "a grant must enter before it can renew");
                Check(await store.TryEnterWorkerJobAsync(a, token) is not null &&
                    await store.TryEnterWorkerJobAsync(b, token) is not null && await AssignAsync(jobs[2], "blocked") is null,
                    "only the two entered grants occupy slots");
                var before = await RowAsync(a);
                var sibling = await RowAsync(b);
                var pair = await ReadTimedJobAsync(a.Job);
                Grant[] mismatches =
                [
                    a with { Worker = "different-worker" },
                    a with { Attempt = "different-attempt" },
                    a with { AttemptNumber = a.AttemptNumber + 1 },
                    a with { Slot = b.Slot },
                    a with { Deadline = a.Deadline + 1 },
                    a with { LeaseUntil = a.LeaseUntil + 1 },
                    a with { Origin = a.Origin with { Creation = a.Origin.Creation + 1 } },
                    a with { Origin = a.Origin with { Actor = b.Job.Actor } },
                    a with { Job = a.Job with { Creation = a.Job.Creation + 1 } },
                    a with { Job = a.Job with { Actor = b.Job.Actor } },
                    a with { Job = a.Job with { Generation = a.Job.Generation + 1 } },
                    a with { Job = a.Job with { Tenant = "different-tenant" } }
                ];
                foreach (var mismatch in mismatches)
                    Check(await RenewAsync(mismatch, extension) is null, "an altered grant cannot renew");
                Check(await RenewAsync(a, TimeSpan.FromMilliseconds(1)) == a && await RowAsync(a) == before,
                    "a shorter request acknowledges the existing horizon without moving it");

                txProbe.AbortCommit = true;
                await ExpectUnacknowledgedAsync(Injected);
                Check(!txProbe.AbortCommit && await RowAsync(a) == before && await RowAsync(b) == sibling &&
                    (await ReadTimedJobAsync(a.Job)).SequenceEqual(pair),
                    "rollback leaves the previous horizon, exact pair and sibling unchanged");

                txProbe.DropAcknowledgement = true;
                await ExpectUnacknowledgedAsync(LostAcknowledgement);
                var landed = await RowAsync(a);
                Check(!txProbe.DropAcknowledgement && landed.LeaseUntil > a.LeaseUntil,
                    "the extension is durable after its acknowledgement is lost");
                var first = await RenewAsync(a, TimeSpan.FromMinutes(4));
                Check(first == (a with { LeaseUntil = landed.LeaseUntil!.Value }) && await RowAsync(a) == landed,
                    "a replay carrying the old horizon observes the committed extension without extending it again");
                var capped = await RenewAsync(first!, TimeSpan.FromMinutes(4));
                Check(capped == (a with { LeaseUntil = a.Deadline }) &&
                    await RenewAsync(a, TimeSpan.FromMinutes(4)) == capped && await RenewAsync(first!, extension) == capped &&
                    await RenewAsync(capped!, extension) == capped &&
                    await RowAsync(a) == (before with { LeaseUntil = a.Deadline }) &&
                    await RowAsync(b) == sibling && (await ReadTimedJobAsync(a.Job)).SequenceEqual(pair) &&
                    await AssignAsync(jobs[2], "still-blocked") is null,
                    "only the acknowledged horizon can extend, it clamps at the immutable deadline and preserves both slots and the durable pair");

                var race = await CreateRetiredOriginAsync(owner, "renewal-expiration-race");
                var winning = await OpenAndEnterAsync(race[0]);
                observe.HoldRenewal = true;
                var renewing = RenewAsync(winning, extension);
                await observe.GrantWritten.Task.WaitAsync(token);
                Task<bool> expiry;
                try
                {
                    await WaitForLeaseAsync(winning);
                    expiry = await ObserveBlockedAttemptAsync(() => store.TryExpireWorkerGrantAsync(winning, token));
                    Check((await RowAsync(winning)).LeaseUntil == winning.LeaseUntil,
                        "the uncommitted renewal remains invisible after the old horizon");
                }
                finally { observe.ReleaseGrant.TrySetResult(); }
                var winner = await renewing;
                Check(winner is not null && winner.LeaseUntil > winning.LeaseUntil &&
                    !await expiry && (await RowAsync(winning)).LeaseUntil == winner.LeaseUntil,
                    "expiry racing an earlier committed extension cannot release the old slot");

                var losing = await OpenAndEnterAsync(race[1]);
                Task<Grant?> delayed;
                await using (var locked = Open())
                await using (var lockTransaction = await locked.Database.BeginTransactionAsync(token))
                {
                    if (postgres)
                        await locked.Database.SqlQuery<string>($"""
                            SELECT "Actor" AS "Value" FROM "FoundationWorkerAssignments"
                            WHERE "Tenant" = {losing.Job.Tenant} AND "Actor" = {losing.Job.Actor}
                            FOR UPDATE
                            """).ToArrayAsync(token);
                    Check(await store.ReadRootTimedJobPublicationTimeAsync(token) < losing.LeaseUntil,
                        "the competing provider lock begins while the old assignment is still eligible");
                    delayed = await ObserveBlockedAttemptAsync(() => RenewAsync(losing, extension));
                    await WaitForLeaseAsync(losing);
                }
                Check(await delayed is null && await store.TryExpireWorkerGrantAsync(losing, token) &&
                    !await store.TryExpireWorkerGrantAsync(losing, token), "a renewal reading the clock after its lock sees actual expiry");
                var replacement = await AssignAsync(race[1], "replacement") ?? throw new InvalidOperationException("No replacement grant.");
                Check(replacement.Job == losing.Job && replacement.Origin == losing.Origin && replacement.Slot == losing.Slot &&
                    replacement.AttemptNumber == losing.AttemptNumber + 1 && await store.TryEnterWorkerJobAsync(replacement, token) is not null &&
                    await RenewAsync(losing, extension) is null && (await RowAsync(replacement)).LeaseUntil == replacement.LeaseUntil,
                    "an expired worker cannot extend the replacement's exact slot or execution deadline");

                async Task<Grant> OpenGrantAsync(AdmissionRow row, TimeSpan duration)
                {
                    var job = new Identity(Tenant, row.Partition, row.Actor, row.Creation, JobKey, row.Generation);
                    return await store.TryGrantWorkerJobAsync(job, "renewing-worker", 2, duration, token) ??
                        throw new InvalidOperationException("Missing renewal grant.");
                }

                async Task<Grant> OpenAndEnterAsync(AdmissionRow row)
                {
                    var grant = await OpenGrantAsync(row, TimeSpan.FromSeconds(5));
                    Check(await store.TryEnterWorkerJobAsync(grant, token) is not null, "the race starts with an entered grant");
                    return grant;
                }

                async Task ExpectUnacknowledgedAsync(string reason)
                {
                    try { await RenewAsync(a, extension); }
                    catch (Exception error) when (error.ToString().Contains(reason, StringComparison.Ordinal)) { return; }
                    throw new InvalidOperationException("Expected provider cut: " + reason);
                }

                async Task<Task<T>> ObserveBlockedAttemptAsync<T>(Func<Task<T>> operation)
                {
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var pending = Task.Run(async () =>
                    {
                        txProbe.Signal.Value = started;
                        return await operation();
                    }, token);
                    await started.Task.WaitAsync(token);
                    if (postgres)
                    {
                        await using var observeLock = Open();
                        while (!await observeLock.Database.SqlQueryRaw<bool>("""
                            SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname=current_database() AND pid<>pg_backend_pid()
                                AND wait_event_type='Lock' AND cardinality(pg_blocking_pids(pid))>0 AND query LIKE 'SELECT a."OriginPartition", a."OriginActor",%') AS "Value"
                            """).SingleAsync(token))
                            await Task.Delay(20, token);
                    }
                    Check(!pending.IsCompleted, postgres ? "the competing operation waits on the PostgreSQL row lock" :
                        "the SQLite writer has requested its transaction while another holds it");
                    return pending;
                }
            }

            async Task VerifySuspendedExpiryAsync(Worker owner, bool entered, bool verifyRenewal = false)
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
                if (verifyRenewal)
                    Check(await store.ReadRootTimedJobPublicationTimeAsync(token) < a.LeaseUntil &&
                        await store.TryRenewWorkerGrantAsync(a, TimeSpan.FromMinutes(1), token) is null &&
                        (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor) == before,
                        "an exact entered grant cannot renew while the workflow remains suspended");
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
                    SELECT "Partition", "Actor", "Creation", "Generation", "JobKey", COALESCE("Deadline", 0) AS "Deadline",
                        "OriginPartition", "OriginActor", "OriginCreation",
                        "Slot", "Worker", "Attempt", "LeaseUntil", "AttemptNumber", "EnteredAt", "ReceiptUntil" FROM "FoundationWorkerAssignments" WHERE "Tenant" = {Tenant}
                    """).ToArrayAsync(token);
            }

            async Task<Worker> TakeAsync(EfStore backing, IKernelStore writer, string node, Func<long>? monotonic = null, Action? afterCutoff = null,
                TimeSpan? lease = null, Action<ActorAdapter>? captureAdapter = null)
            {
                await backing.EnableRootSelfSendsAsync(token);
                await backing.EnableRootJobsAsync(token);
                await backing.EnableRootChildrenAsync(token);
                var roots = postgres ? backing.BindWorkerNode(actor.Withholds) : backing.BindSqliteWorkerNode(actor.Withholds);
                var adapter = new ActorAdapter(backing.WorkerHeaders(roots), actor, backing.RootSelfIssuer,
                    rootJobHandle: backing.RootJobHandle, rootTimedJobClock: backing.ReadRootTimedJobPublicationTimeAsync);
                captureAdapter?.Invoke(adapter);
                var settings = new WorkerOptions { Lease = lease ?? TimeSpan.FromSeconds(35), PassTurnBudget = 1, AfterTimedJobCutoff = afterCutoff };
                if (monotonic is not null) settings = settings with { Monotonic = monotonic };
                var worker = new Worker(node, 0, writer, adapter, settings);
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

    private sealed record CascadeLoad(int Jobs, int Children, bool StartsCarrier = false);
    private sealed record CascadeLedger(long Revision, int Cursor);

    private sealed record TimedRow(string Id, string Kind, long Seq, long Due, long JobGeneration, string Payload);

    private sealed record TimedObservation(string Kind, string Payload);

    private sealed record AdmissionCounts(long Jobs, long Births, long Messages);

    private sealed class BoundReceiptProbe(CancellationToken token) : IObserver<DiagnosticListener>,
        IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> _listeners = [];
        private IDisposable? _all;
        private string? _loss;
        private int _armed;
        private Guid? _transaction;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Arm(string? loss = null)
        {
            _loss = loss;
            Volatile.Write(ref _armed, 1);
            _all = DiagnosticListener.AllListeners.Subscribe(this);
        }

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
                lock (_listeners)
                    _listeners.Add(listener.Subscribe(this, name => name == RelationalEventId.CommandExecuting.Name ||
                        name == RelationalEventId.TransactionCommitted.Name));
        }

        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (entry.Value is CommandEventData { Context: KernelDb { UsesRootWorkerAssignments: true } db } command &&
                command.Command.CommandText.Contains("\"ReceiptResult\"", StringComparison.Ordinal) && Interlocked.Exchange(ref _armed, 0) != 0)
            {
                _transaction = db.Database.CurrentTransaction?.TransactionId;
                if (_loss != "kill-after") WaitAtCut();
                if (_loss == "loss-before") throw new StoreException(Failure.Unknown, "Injected loss before the qualified settlement commit.");
            }
            else if (_loss is "loss-after" or "kill-after" && entry.Key == RelationalEventId.TransactionCommitted.Name &&
                entry.Value is TransactionEndEventData committed && committed.TransactionId == _transaction)
            {
                if (_loss == "kill-after") WaitAtCut();
                else throw new StoreException(Failure.Unknown, "Injected loss after the qualified settlement commit.");
            }
        }

        private void WaitAtCut()
        {
            Entered.TrySetResult();
            Release.Task.WaitAsync(token).GetAwaiter().GetResult();
        }

        public void OnError(Exception error) { }
        public void OnCompleted() { }

        public void Dispose()
        {
            Release.TrySetResult();
            _all?.Dispose();
            lock (_listeners)
                foreach (var listener in _listeners) listener.Dispose();
        }
    }

    private sealed record AdmissionRow(int Partition, string Actor, long Creation, long Generation, string JobKey, long Deadline,
        int OriginPartition, string OriginActor, long OriginCreation, int? Slot, string? Worker, string? Attempt, long? LeaseUntil, int AttemptNumber, long? EnteredAt, long? ReceiptUntil);

    private static void Check(bool success, string witness)
    {
        if (!success) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
    }

    private static bool IsOutcomeConstraint(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is SqliteException { SqliteExtendedErrorCode: 787 } ||
                current is Npgsql.PostgresException { SqlState: "23514" } postgres &&
                postgres.MessageText == "A recover outcome entry requires the checkpoint write at its revision") return true;
        }
        return false;
    }

    private sealed class ParkCascadeProbe(string cut) : DbCommandInterceptor
    {
        private string? _control;
        private string? _reference;
        private string? _actor;
        private string? _tail;

        internal bool Applied { get; private set; }
        internal bool Enabled => cut is "park-attached-stale-ledger" or "park-attached-wrong-ledger" or
            "park-attached-missing-ledger" or "park-attached-wrong-control" or "park-attached-missing-control" or "park-attached-missing-protection";

        internal void Arm(string reference, long revision, string actor, string tail)
        {
            _control = EfStore.ChildCascadePrefix(reference) + FormattableString.Invariant($"{revision}.{CascadeProtocol.PageLimit}");
            _reference = reference;
            _actor = actor;
            _tail = tail;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_control is null || !command.CommandText.StartsWith("INSERT INTO \"Messages\"", StringComparison.Ordinal)) return result;
            var parameters = command.Parameters.Cast<DbParameter>();
            var id = parameters.SingleOrDefault(parameter => Equals(parameter.Value, _control));
            if (id is null || !parameters.Any(parameter => Equals(parameter.Value, EfStore.RootChildCascadeWire))) return result;
            Check(command.Transaction is not null, "the selected continuation is being inserted in the real terminal transaction");
            _control = null;
            if (cut == "park-attached-missing-control")
            {
                Applied = true;
                return InterceptionResult<int>.SuppressWithResult(1);
            }
            if (cut == "park-attached-wrong-control")
            {
                id.Value = (string)id.Value! + "-wrong";
                Applied = true;
                return result;
            }

            await using var mutation = command.Connection!.CreateCommand();
            mutation.Transaction = command.Transaction;
            mutation.CommandText = cut switch
            {
                "park-attached-stale-ledger" => """UPDATE "FoundationRootChildCascades" SET "Revision" = "Revision" - 1 WHERE "Reference" = @reference""",
                "park-attached-wrong-ledger" => """UPDATE "FoundationRootChildCascades" SET "Cursor" = "Cursor" - 1 WHERE "Reference" = @reference""",
                "park-attached-missing-ledger" => """DELETE FROM "FoundationRootChildCascades" WHERE "Reference" = @reference""",
                "park-attached-missing-protection" => """DELETE FROM "FoundationProtectedTimedJobs" WHERE "Actor" = @actor AND "Id" = @tail""",
                _ => throw new InvalidOperationException("Expected a known guard perturbation.")
            };
            if (cut == "park-attached-missing-protection")
            {
                AddParameter("actor", _actor!);
                AddParameter("tail", _tail!);
            }
            else AddParameter("reference", _reference!);
            Check(await mutation.ExecuteNonQueryAsync(cancellationToken) == 1, "the probe changed exactly one row before the deferred guard");
            Applied = true;
            return result;

            void AddParameter(string name, string value)
            {
                var parameter = mutation.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value;
                mutation.Parameters.Add(parameter);
            }
        }
    }

    private sealed class TransactionProbe(BeginProbe transaction) : DbCommandInterceptor
    {
        internal bool AbortAdmission { get; set; }
        internal bool AbortResult { get; set; }
        internal bool AbortRemoval { get; set; }
        internal bool LoseResultAcknowledgement { get; set; }
        internal bool HoldGrant { get; set; }
        internal bool HoldRenewal { get; set; }
        internal bool RollBackGrant { get; set; }
        internal bool AbortDeferredArm { get; set; }
        internal bool LoseDeferredArmReply { get; set; }
        internal TaskCompletionSource GrantWritten { get; private set; } = NewSignal();
        internal TaskCompletionSource ReleaseGrant { get; private set; } = NewSignal();

        internal void Reset() => (GrantWritten, ReleaseGrant) = (NewSignal(), NewSignal());
        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("UPDATE \"FoundationWorkerAssignments\" SET \"EnteredAt\"", StringComparison.Ordinal) &&
                command.CommandText.Contains("\"Deadline\" =", StringComparison.Ordinal))
            {
                if (AbortDeferredArm)
                {
                    AbortDeferredArm = false;
                    throw new InvalidOperationException(Injected);
                }
                if (LoseDeferredArmReply)
                {
                    LoseDeferredArmReply = false;
                    transaction.DropAcknowledgement = true;
                }
            }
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
            if (LoseResultAcknowledgement && result == 1 && command.CommandText.StartsWith("UPDATE \"FoundationWorkerAssignments\"", StringComparison.Ordinal) &&
                command.CommandText.Contains("\"ReceiptUntil\" =", StringComparison.Ordinal))
            {
                LoseResultAcknowledgement = false;
                transaction.DropAcknowledgement = true;
            }
            if (HoldRenewal && command.CommandText.StartsWith("UPDATE \"FoundationWorkerAssignments\" SET \"LeaseUntil\" =", StringComparison.Ordinal))
            {
                HoldRenewal = false;
                Check(command.Transaction is not null && result == 1, "the renewal has staged its exact store row");
                GrantWritten.SetResult();
                await ReleaseGrant.Task.WaitAsync(cancellationToken);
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
        internal bool DropAcknowledgement { get; set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (!DropAcknowledgement) return Task.CompletedTask;
            DropAcknowledgement = false;
            throw new InvalidOperationException(LostAcknowledgement);
        }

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

    private sealed class FixtureActor(bool callbackArguments = false, string type = Kind, bool deferredBudget = false) : Contract.IActorType
    {
        private bool _holdWithholdsAfterTurn;
        internal Action? HoldWithholds { get; set; }
        internal Func<Contract.IJob, CancellationToken, ValueTask<object?>>? QualifiedCallback { get; set; }
        internal int Entries { get; private set; }
        internal Dictionary<string, JobFinished> Applied { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, JobFinished> AppliedDeadline { get; } = new(StringComparer.Ordinal);
        public string Type => type;
        public bool Withholds(Contract.ActorHeader header)
        {
            if (_holdWithholdsAfterTurn) HoldWithholds?.Invoke();
            return false;
        }
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) =>
            new([], [new Contract.JobSpec(JobKey, null) { Deadline = Json.Read<long>(state) }], []);
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token)
        {
            Entries++;
            if (QualifiedCallback is { } execute) return execute(job, token);
            throw new InvalidOperationException("An unassigned driver must not enter this actor.");
        }

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            if (turn.Inbox is [{ Kind: HoldResultStop }])
            {
                _holdWithholdsAfterTurn = true;
                turn.State = Json.Write(0L);
                turn.Record(HoldResultStop);
                return ValueTask.CompletedTask;
            }
            if (turn.Inbox is [{ Kind: Contract.Kinds.Suspend or Contract.Kinds.Resume }]) return ValueTask.CompletedTask;
            if (turn.Inbox is [{ Kind: Contract.Kinds.Terminate }])
                turn.End(Contract.ActorStatus.Cancelled);
            else if (turn.Header.TypeData == "cascade-outer")
            {
                if (turn.Inbox is [{ Kind: Contract.Kinds.Start }])
                {
                    turn.Start(new(Kind, "cascade-parent"));
                    turn.State = "0";
                }
            }
            else if (turn.Header.TypeData == "cascade-parent")
            {
                if (turn.Inbox is [{ Kind: "load-cascade", Payload: { } payload }])
                {
                    var load = Json.Read<CascadeLoad>(payload);
                    for (var i = 0; i < load.Jobs; i++) turn.StartJob($"page-job-{i:D4}", timeout: TimeSpan.FromMinutes(10));
                    for (var i = 0; i < load.Children; i++) turn.Start(new(Kind, "cascade-child"));
                    if (load.StartsCarrier) turn.Start(new(Kind, "carrier"), detached: true);
                    turn.State = Json.Write(load.Jobs);
                }
                else if (turn.Inbox is [{ Kind: "park-cascade" }]) throw new InvalidOperationException("Diagnostic attached Park.");
                else if (turn.Inbox is [{ Kind: "author-end" }]) turn.End(Contract.ActorStatus.Cancelled);
                else if (turn.Inbox is [{ Kind: Contract.Kinds.Start }]) turn.State = "0";
            }
            else if (turn.Header.TypeData == "cascade-child") turn.State = "0";
            else if (turn.Header.TypeData == "parent")
            {
                for (var index = 0; index < 3; index++) turn.Start(new(Kind, "carrier"), detached: true);
                turn.End(Contract.ActorStatus.Finished);
            }
            else if (turn.Header.TypeData == "live-owner-peer")
                turn.End(Contract.ActorStatus.Finished);
            else if (turn.Header.TypeData is DeadlineFixture or LaterDeadlineFixture or BoundWakeLongFixture or BoundWakeRouteFixture)
            {
                if (turn.Inbox is [{ Kind: Contract.Kinds.JobFinished, Payload: { } result }])
                {
                    AppliedDeadline.Add(turn.Header.Ref.Id, Json.Read<JobFinished>(result));
                    turn.State = result;
                }
                else
                {
                    if (turn.Header.TypeData == LaterDeadlineFixture) turn.StartJob(SiblingJob, timeout: TimeSpan.FromMinutes(2));
                    var time = turn.Header.TypeData switch { BoundWakeLongFixture => 20_000, BoundWakeRouteFixture => 120_000, _ => 4_000 };
                    turn.StartJob(JobKey, timeout: TimeSpan.FromMilliseconds(time));
                    if (turn.Header.TypeData == DeadlineFixture) turn.StartJob(SiblingJob, timeout: TimeSpan.FromMinutes(2));
                    turn.StartJob(QueuedJob, timeout: TimeSpan.FromMinutes(2));
                    turn.State = Json.Write(checked(turn.Now + time));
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
                var timeout = deferredBudget && turn.Header.TypeData == "carrier" ? DeferredProofBudget : TimeSpan.FromMinutes(2);
                turn.StartJob(JobKey, callbackArguments && turn.Header.TypeData == "carrier" ? CallbackArguments : null, timeout);
                turn.State = Json.Write(checked(turn.Now + (long)timeout.TotalMilliseconds));
            }
            return ValueTask.CompletedTask;
        }
    }
}
