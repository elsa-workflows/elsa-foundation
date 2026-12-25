using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Contract = Kernel.Foundation.Contracts;
using Grant = Kernel.Durable.WorkerJobGrant;
using Identity = Kernel.Durable.WorkerJobIdentity;
using ResultDisposition = Kernel.Durable.WorkerResultDisposition;
using Stage = Kernel.Durable.StageWorkerCompletion;
using Origin = Kernel.Durable.WorkerJobOrigin;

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
    private const string Injected = "Rollback the assigned-work fixture transaction.";
    private const string LostAcknowledgement = "Lose only the committed worker result acknowledgement.";

    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch, bool liveOwner = false, string? hostMode = null, bool renewal = false, int? cascadeJobs = null,
        int cascadeChildren = 1, bool authoredCascade = false, string cascadeCut = "normal", bool stagedCompletion = false)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = budget.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("worker-assignment-");
        try
        {
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres) options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
                throw new InvalidOperationException("Set a fresh private PostgreSQL fixture database."));
            else options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory!.FullName, "assignments.db") }.ToString());
            var txProbe = new BeginProbe();
            var observe = new TransactionProbe(txProbe);
            options.AddInterceptors(observe, txProbe);
            var eventHost = new RootPublicEventHost(Kind, false);
            KernelDb Open() => KernelDb.ForRoots(options.Options, eventHost);
            var actor = new FixtureActor(stagedCompletion);
            var partitions = hostMode is null ? 1 : 2;
            EfStore Store() => new(Open, postgres, fenceInBatch)
            {
                CommitSql = CommitSql.Owned,
                SharesWorkerJobOrigin = (type, data) => type == Kind && data == "carrier"
            };
            var store = Store();
            await using (var db = Open())
            {
                if (postgres) Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "PostgreSQL starts empty");
                await ProductStore.PrepareAsync(db, token, partitions);
            }
            var pg = new PostgresRootAdmission(Open, TimeSpan.FromMinutes(1));
            var sqlite = new SqliteRootAdmission(Open, TimeSpan.FromMinutes(1));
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
                    var requests = Kernel.Foundation.Sqlite.SqliteEmbeddedHosting.CreateRequests(path, node, Kind);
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

            if (stagedCompletion)
            {
                await VerifyRetryAsync();
                await VerifyOfferAsync();
                return await VerifyCompletionStagingAsync();
            }
            if (cascadeJobs is { } count)
                return await VerifyCascadePageAsync(count);
            var rollback = await StartAsync("atomic-birth", "waiting");

            async Task VerifyOfferAsync()
            {
                var offerStore = Store();
                await using var owner = await TakeAsync(offerStore, offerStore, "offer-owner");
                var siblings = await CreateRetiredOriginAsync(owner, "offer-origin");
                var workers = offerStore.WorkerJobs;
                var row = siblings[0];
                var job = new Identity(Tenant, row.Partition, row.Actor, row.Creation, JobKey, row.Generation);
                async Task<Grant> AssignAsync(int priorAttempt, TimeSpan lease) =>
                    await offerStore.TryGrantWorkerJobAsync(job, "offering-host", 1, lease, token, priorAttempt) ?? throw new InvalidOperationException("Missing grant.");
                Task<Grant?> TakeOfferAsync(OfferedWorkerJob offered) =>
                    workers.TryTakeOfferedWorkerJobAsync(offered, "running-host", TimeSpan.FromSeconds(30), token);
                static OfferedWorkerJob Carry(Grant grant) => OfferedWorkerJob.Read(new OfferedWorkerJob(grant.Job, grant.Attempt).ToReference());

                var lost = await AssignAsync(0, TimeSpan.FromSeconds(1));
                while (await offerStore.ReadRootTimedJobPublicationTimeAsync(token) <= lost.LeaseUntil) await Task.Delay(20, token);
                Check(await workers.ReadOfferedWorkerDispatchAsync(Carry(lost), null, token) is null && await TakeOfferAsync(Carry(lost)) is null &&
                    await workers.TryExpireWorkerGrantAsync(lost, token), "an offer that nobody used ends with its lease");

                var returned = await AssignAsync(1, TimeSpan.FromMinutes(5));
                Check(await workers.TryReturnOfferedWorkerJobAsync(Carry(returned), token) && !await workers.TryReturnOfferedWorkerJobAsync(Carry(returned), token) &&
                    await TakeOfferAsync(Carry(returned)) is null, "a returned offer ends at once");

                var second = await AssignAsync(2, TimeSpan.FromMinutes(5));
                Check(await TakeOfferAsync(Carry(lost)) is null && await workers.ReadOfferedWorkerDispatchAsync(Carry(second), null, token) is { Queued.PriorAttempt: 3 },
                    "only the latest offer of a job counts");
                var takes = await Task.WhenAll(TakeOfferAsync(Carry(second)), TakeOfferAsync(Carry(second)));
                var taken = takes.Single(take => take is not null)!;
                Check(taken with { LeaseUntil = 0 } == second with { Worker = "running-host", Attempt = taken.Attempt, LeaseUntil = 0 } &&
                    taken.Attempt != second.Attempt && taken.LeaseUntil < second.LeaseUntil,
                    "one of two hosts gets the offered attempt, in the same slot and with the same deadline");
                Check(!await workers.TryReleaseWorkerGrantAsync(second, token) && await workers.TryRenewWorkerGrantAsync(second, TimeSpan.FromMinutes(5), token) is null &&
                    await offerStore.TryEnterWorkerJobAsync(second, token) is null && await offerStore.TryEnterWorkerJobAsync(taken, token) is not null,
                    "the host that offered the job has no say in it any more");
                Check(await TakeOfferAsync(Carry(second)) is null && await TakeOfferAsync(Carry(taken)) is null, "a job that runs cannot be taken");
                Check(!await workers.TryReturnOfferedWorkerJobAsync(Carry(second), token) && !await workers.TryReturnOfferedWorkerJobAsync(Carry(taken), token),
                    "a job that runs cannot be returned");
                await owner.ReleaseAsync(token);
            }

            async Task VerifyRetryAsync()
            {
                var retryStore = Store();
                await using var owner = await TakeAsync(retryStore, retryStore, "retry-owner");
                var siblings = await CreateRetiredOriginAsync(owner, "retry-origin");
                var workers = retryStore.WorkerJobs;
                var (job, sibling) = (JobOf(siblings[0]), JobOf(siblings[1]));
                var result = new JobFinished(JobKey, Json.Write("late value"), null);

                // A pool of their own keeps the jobs of earlier checks out of the counts.
                var queue = new JobQueue(Tenant, "retry");
                await UpdateAsync($"""UPDATE "elsa_engine_worker_assignment" SET "Pool" = {queue.Pool} WHERE "Actor" IN ({job.Actor}, {sibling.Actor})""");
                Check(await CountStartableAsync(jobsPerWorkflow: 2) == 2 && await CountStartableAsync(jobsPerWorkflow: 1) == 1, "a free worker cannot start more jobs of a workflow than its limit");

                // The only slot of the origin.
                Task<Grant?> AssignAsync(Identity target, int priorAttempt, TimeSpan lease) =>
                    retryStore.TryGrantWorkerJobAsync(target, "retry-worker", 1, lease, token, priorAttempt);
                var first = await AssignAsync(job, 0, TimeSpan.FromMinutes(1)) ?? throw new InvalidOperationException("Missing first grant.");
                Check(await workers.TryRetryWorkerJobAsync(first, TimeSpan.Zero, token) == RetryWorkerJob.Refused,
                    "a job that has not started cannot report a failure");
                Check(await retryStore.TryEnterWorkerJobAsync(first, token) is not null, "the first attempt starts");
                Check(await workers.TryRetryWorkerJobAsync(first, TimeSpan.FromDays(1), token) == RetryWorkerJob.TooLate &&
                    await RetryStateAsync(job) is { FailedAttempts: 0, AvailableAt: null, Slot: 1 },
                    "a failure is not retried past the deadline, and the attempt can still report it as the result");

                txProbe.AbortCommit = true;
                try
                {
                    await workers.TryRetryWorkerJobAsync(first, TimeSpan.FromSeconds(2), token);
                    throw new InvalidOperationException("The reported failure did not roll back.");
                }
                catch (Exception error) when (!txProbe.AbortCommit && error.ToString().Contains(Injected, StringComparison.Ordinal)) { }
                Check(await workers.TryRetryWorkerJobAsync(first, TimeSpan.FromSeconds(2), token) == RetryWorkerJob.Retried &&
                    await workers.TryRetryWorkerJobAsync(first, TimeSpan.FromSeconds(2), token) == RetryWorkerJob.Refused &&
                    await workers.StageWorkerCompletionAsync(first, result, token) == Stage.Refused &&
                    await RetryStateAsync(job) is { FailedAttempts: 1, AvailableAt: not null, Slot: null, EnteredAt: null },
                    "a failure counts once however often it is reported, and its attempt can report nothing else");
                Check((await workers.ReadQueuedWorkerJobsAsync(queue, 0, null, 24, token)).Jobs.All(queued => queued.Job != job) &&
                    await AssignAsync(job, 1, TimeSpan.FromSeconds(1)) is null &&
                    await CountStartableAsync(jobsPerWorkflow: 2) == 1, "no worker gets the job during the delay");
                var other = await AssignAsync(sibling, 0, TimeSpan.FromSeconds(30)) ?? throw new InvalidOperationException("The delayed job kept its slot.");
                Check(await CountStartableAsync(jobsPerWorkflow: 1) == 0, "a workflow without a free slot has no job to start");
                Check(await workers.TryReleaseWorkerGrantAsync(other, token), "the sibling used the slot during the delay");
                await UpdateAsync($"""UPDATE "elsa_engine_actor" SET "Suspended" = TRUE WHERE "Id" = {sibling.Actor}""");
                Check(await CountStartableAsync(jobsPerWorkflow: 2) == 0, "a suspended workflow has no job to start");
                await UpdateAsync($"""UPDATE "elsa_engine_actor" SET "Suspended" = FALSE WHERE "Id" = {sibling.Actor}""");

                var available = (await RetryStateAsync(job)).AvailableAt!.Value;
                while (await retryStore.ReadRootTimedJobPublicationTimeAsync(token) < available) await Task.Delay(20, token);
                Check((await workers.ReadQueuedWorkerJobsAsync(queue, 0, null, 24, token)).Jobs.Any(queued => queued.Job == job),
                    "the job waits for a worker again after the delay");
                var second = await AssignAsync(job, 1, TimeSpan.FromSeconds(1)) ?? throw new InvalidOperationException("Missing second grant.");
                Check(second.AttemptNumber == 2 && second.Deadline == first.Deadline && await retryStore.TryEnterWorkerJobAsync(second, token) is not null,
                    "the next attempt keeps the deadline");
                while (await retryStore.ReadRootTimedJobPublicationTimeAsync(token) <= second.LeaseUntil) await Task.Delay(20, token);
                Check(await workers.TryRetryWorkerJobAsync(second, TimeSpan.Zero, token) == RetryWorkerJob.Refused &&
                    await workers.TryExpireWorkerGrantAsync(second, token) &&
                    await RetryStateAsync(job) is { FailedAttempts: 1, AvailableAt: null, Slot: null },
                    "a lost worker is no failure, and the job is available at once");
                await owner.ReleaseAsync(token);

                async Task<int> CountStartableAsync(int jobsPerWorkflow) =>
                    (await workers.CountWorkerJobsAsync(queue, 1_000, jobsPerWorkflow, token)).Waiting;

                async Task UpdateAsync(FormattableString sql)
                {
                    await using var db = Open();
                    await db.Database.ExecuteSqlAsync(sql, token);
                }

                static Identity JobOf(AdmissionRow row) => new(Tenant, row.Partition, row.Actor, row.Creation, JobKey, row.Generation);

                async Task<RetryState> RetryStateAsync(Identity target)
                {
                    await using var db = Open();
                    return await db.Database.SqlQuery<RetryState>($"""
                        SELECT "FailedAttempts", "AvailableAt", "Slot", "EnteredAt" FROM "elsa_engine_worker_assignment"
                        WHERE "Tenant" = {Tenant} AND "Partition" = {target.Partition} AND "Actor" = {target.Actor}
                        """).SingleAsync(token);
                }
            }

            async Task<int> VerifyCompletionStagingAsync()
            {
                var receipt = TimeSpan.FromMinutes(2);
                var success = new JobFinished(JobKey, Json.Write("staged value"), null);
                var reportedDeadline = new JobFinished(JobKey, null, "timeout");
                var failure = new JobFinished(JobKey, null, "The background job failed: timeout");
                await using var first = await TakeAsync(store, store, "before-staging");
                var jobs = await CreateRetiredOriginAsync(first, "completion-origin");
                var workerStore = Store();
                var workerRoots = await BindCallbackStoreAsync(workerStore);
                var headers = workerStore.WorkerHeaders(workerRoots);
                var adapter = new ActorAdapter(headers, actor, workerStore.RootSelfIssuer,
                    rootJobHandle: workerStore.RootJobHandle, rootTimedJobClock: workerStore.ReadRootTimedJobPublicationTimeAsync);
                var queued = jobs.Select(job => new Identity(Tenant, job.Partition, job.Actor, job.Creation, JobKey, job.Generation)).ToArray();
                Task<Grant?> AssignAsync(Identity job, int priorAttempt, TimeSpan? lease = null) =>
                    workerStore.TryGrantWorkerJobAsync(job, "completion-worker", 2, lease ?? TimeSpan.FromMinutes(1), token, priorAttempt);
                var a = await AssignAsync(queued[0], 0) ?? throw new InvalidOperationException("Missing first grant.");
                var b = await AssignAsync(queued[1], 0, TimeSpan.FromSeconds(6)) ?? throw new InvalidOperationException("Missing sibling grant.");
                Check(a.Origin == b.Origin && a.Slot != b.Slot && await AssignAsync(queued[2], 0) is null,
                    "exact siblings fill capacity before either offers a completion");
                Check(await workerStore.WorkerJobs.StageWorkerCompletionAsync(a, success, token) == Stage.Refused,
                    "a grant without committed entry cannot stage a completion");
                var aReference = await PhysicalReferenceAsync(a);
                var bReference = await PhysicalReferenceAsync(b);
                if (!postgres)
                {
                    var empty = await ReadWhileWriterHeldAsync();
                    Check(empty is { Grants.Length: 0, Next: null },
                        "an empty SQLite staged discovery page completes while a separate writer owns the database");
                }
                Contract.ActorHeader? withheldHeader = null;
                var beforeWithholding = (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor);
                var withholdingActor = new FixtureActor(type: Kind)
                {
                    Withhold = header =>
                    {
                        withheldHeader = header;
                        return true;
                    }
                };
                var withholdingAdapter = new ActorAdapter(headers, withholdingActor, workerStore.RootSelfIssuer,
                    rootJobHandle: workerStore.RootJobHandle, rootTimedJobClock: workerStore.ReadRootTimedJobPublicationTimeAsync);
                var withheld = await workerStore.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(a, a.Worker, withholdingAdapter, token);
                var unspent = (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor);
                Check(withheld is null && withholdingActor.Entries == 0 &&
                    withheldHeader is { Status: Contract.ActorStatus.Running, TypeData: "carrier", Parent: null } &&
                    withheldHeader.Ref.Id == aReference && withheldHeader.Tenant == Tenant && withheldHeader.Type == Kind &&
                    unspent == beforeWithholding && unspent.EnteredAt is null &&
                    (await TimedRowsAsync(a)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                    "the authored predicate sees the exact bound Running header and refuses without spending the grant");
                actor.QualifiedCallback = async (job, _) =>
                {
                    var attempted = job.Actor.Id == aReference ? a : b;
                    var entry = (await ReadAssignmentsAsync()).Single(row => row.Actor == attempted.Job.Actor);
                    Check(job.Tenant == Tenant && job.Actor.Id == await PhysicalReferenceAsync(attempted) &&
                        job.Arguments == CallbackArguments && job.Key == attempted.Job.Key &&
                        job.AttemptId == attempted.Attempt && job.AttemptNumber == attempted.AttemptNumber &&
                        job.Deadline == attempted.Deadline && entry.EnteredAt is not null && entry.Attempt == job.AttemptId,
                        "the registered callback sees only its committed body, binding, attempt and deadline after entry commits");
                    if (job.Actor.Id == bReference) throw new InvalidOperationException(reportedDeadline.Error);
                    Check(await ExecuteAsync(a) is null && actor.Entries == 1,
                        "redelivery is refused while the original callback is still running");
                    return "staged value";
                };
                var foreign = new ActorAdapter(headers, actor, store.RootSelfIssuer,
                    rootJobHandle: workerStore.RootJobHandle, rootTimedJobClock: workerStore.ReadRootTimedJobPublicationTimeAsync);
                var wrongModel = new ActorAdapter(headers, new FixtureActor(type: "another-model"), workerStore.RootSelfIssuer,
                    rootJobHandle: workerStore.RootJobHandle, rootTimedJobClock: workerStore.ReadRootTimedJobPublicationTimeAsync);
                Check(await workerStore.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(a, a.Worker, foreign, token) is null &&
                    await workerStore.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(a, a.Worker, wrongModel, token) is null &&
                    await workerStore.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(a, "another-worker", adapter, token) is null &&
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
                await VerifyBindingChangedAsync(refuseUpdated: true);
                await VerifyBindingChangedAsync(refuseUpdated: false);
                var callbackSuccess = await ExecuteAsync(a);
                var callbackFailure = await ExecuteAsync(b);
                Check(callbackSuccess == success && callbackFailure == failure && actor.Entries == 2 &&
                    await ExecuteAsync(a) is null && await ExecuteAsync(b) is null,
                    $"each committed entry runs once and preserves the timeout text as a handler failure (actual error: {callbackFailure?.Error})");
                var liveBinding = Bind(store, first);
                var rejectedReport = liveBinding.SubmitAsync(b, reportedDeadline, receipt, token);
                if (!rejectedReport.IsCompleted)
                {
                    await first.WokenAsync(null, token);
                    await first.RunAsync(token);
                }
                Check(await rejectedReport == ResultDisposition.Refused &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(b, reportedDeadline, token) == Stage.Refused &&
                    await PendingAsync(b.Job) is null && (await TimedRowsAsync(b)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]) &&
                    (await ReadAssignmentsAsync()).Single(row => row.Actor == b.Job.Actor) is { ReceiptUntil: null, Slot: { } blockedSlot } &&
                    blockedSlot == b.Slot, "a reported deadline cannot stage, settle or release the matching entered grant");
                var legacyReport = JobResultEncoding.Payload(reportedDeadline);
                var beforeLegacyReport = (await ReadAssignmentsAsync()).Single(row => row.Actor == b.Job.Actor);
                Check(await SetLegacyReportAsync(b, null, legacyReport) == 1, "an older worker's unaccepted report is present");
                var legacyDisposition = await AcceptAsync(first, liveBinding, b);
                Check(legacyDisposition == ResultDisposition.Refused &&
                    (await ReadAssignmentsAsync()).Single(row => row.Actor == b.Job.Actor) == beforeLegacyReport &&
                    await PendingAsync(b.Job) == legacyReport && (await TimedRowsAsync(b)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]) &&
                    await AssignAsync(queued[2], 0) is null && actor.Applied.Count == 0,
                    $"a staged report cannot claim the deadline or release the grant (actual disposition: {legacyDisposition})");
                Check(await SetLegacyReportAsync(b, legacyReport, null) == 1, "remove only the test-seeded legacy report");
                Check(await workerStore.WorkerJobs.StageWorkerCompletionAsync(a with { Attempt = b.Attempt }, success, token) == Stage.Refused &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(a with { Origin = a.Origin with { Creation = 2 } }, success, token) == Stage.Refused,
                    "the entered grant must match both attempt and origin");
                txProbe.AbortCommit = true;
                try
                {
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(a, success, token);
                    throw new InvalidOperationException("The fixture's staging write did not roll back.");
                }
                catch (Exception error) when (!txProbe.AbortCommit && error.ToString().Contains(Injected, StringComparison.Ordinal)) { }
                var before = (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor);
                Check(await PendingAsync(a.Job) is null && before.Slot == a.Slot && before.ReceiptUntil is null &&
                    (await TimedRowsAsync(a)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                    "staging rollback preserves the pair and slot with no body or receipt");
                Check(await workerStore.WorkerJobs.StageWorkerCompletionAsync(a, callbackSuccess!, token) == Stage.Staged &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(b, callbackFailure!, token) == Stage.Staged &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(a, success, token) == Stage.AlreadyStaged &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(a, failure, token) == Stage.Refused &&
                    await AssignAsync(queued[2], 0) is null && actor.Applied.Count == 0,
                    "staging retains exact success and error without accepting either or releasing capacity");
                var epoch = first.EpochOf(0);
                var page = postgres ? await store.WorkerJobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 1, token) :
                    await ReadWhileWriterHeldAsync() ?? throw new InvalidOperationException("The populated SQLite page waited for the writer.");
                var second = await store.WorkerJobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, page.Next, 1, token);
                var end = await store.WorkerJobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, second.Next, 1, token);
                Check(page.Grants.SequenceEqual([a]) && page.Next == a.Job && second.Grants.SequenceEqual([b]) && second.Next == b.Job &&
                    end is { Grants.Length: 0, Next: null } &&
                    (await store.WorkerJobs.ReadStagedWorkerCompletionsAsync("other-tenant", 0, null, 1, token)).Grants.Length == 0,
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
                while (await successorStore.ReadRootTimedJobPublicationTimeAsync(token) <= b.LeaseUntil) await Task.Delay(20, token);
                var heldResult = await PendingAsync(b.Job);
                var latePage = await successorStore.WorkerJobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 1, token);
                Check(await successorStore.ReadRootTimedJobPublicationTimeAsync(token) < b.Deadline &&
                    heldResult == JobResultEncoding.Payload(callbackFailure!) && latePage.Grants.SequenceEqual([b]) && latePage.Next == b.Job &&
                    !await workerStore.WorkerJobs.TryExpireWorkerGrantAsync(b, token) &&
                    await workerStore.WorkerJobs.TryRenewWorkerGrantAsync(b, TimeSpan.FromSeconds(30), token) is null &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(b, callbackFailure!, token) == Stage.Refused &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(b, success, token) == Stage.Refused &&
                    await AssignAsync(b.Job, 1) is null, "saved result remains discoverable without allowing a new grant, renewal or restaging");
                var staleReport = binding.SubmitAsync(b, callbackFailure!, receipt, token);
                if (!staleReport.IsCompleted)
                {
                    await successor.WokenAsync(null, token);
                    await successor.RunAsync(token);
                }
                Check(await staleReport == ResultDisposition.Refused &&
                    await AcceptAsync(successor, binding, b with { Attempt = a.Attempt }) == ResultDisposition.Refused &&
                    await PendingAsync(b.Job) == heldResult && (await TimedRowsAsync(b)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                    "an expired worker and a mismatched owner request cannot settle or change the saved result");
                var spare = await AssignAsync(queued[2], 0, TimeSpan.FromSeconds(6)) ?? throw new InvalidOperationException("Missing refill.");
                Check(spare.Slot == a.Slot && spare.Slot != b.Slot &&
                    await AcceptAsync(successor, binding, b) == ResultDisposition.Accepted,
                    "the queued sibling can use only the slot actually released");
                await DriveAsync(successor, () => Task.FromResult(actor.Applied.Count == 2));
                Check(actor.Applied[aReference] == callbackSuccess && actor.Applied[bReference] == callbackFailure &&
                    await AcceptAsync(successor, binding, a) == ResultDisposition.AlreadyAccepted &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(a, success, token) == Stage.AlreadyAccepted &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(a, failure, token) == Stage.Refused &&
                    await ExecuteAsync(a) is null && await ExecuteAsync(b) is null && actor.Entries == 2,
                    "the exact success and error each apply once and receipt replay cannot change the disposition");

                Check(await workerStore.TryEnterWorkerJobAsync(spare, token) is not null &&
                    await PendingAsync(spare.Job) is null, "the refilled worker entered and died before writing a result");
                while (await successorStore.ReadRootTimedJobPublicationTimeAsync(token) <= spare.LeaseUntil) await Task.Delay(20, token);
                var expired = await successorStore.WorkerJobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 1, token);
                Check(expired.Grants.Length == 0 && expired.Next is null && await PendingAsync(spare.Job) is null &&
                    await AcceptAsync(successor, binding, spare) == ResultDisposition.Refused &&
                    (await TimedRowsAsync(spare)).SequenceEqual([Kinds.JobDeadline, Kinds.Job]),
                    "a worker without a stored result cannot settle after expiry");
                Check(await workerStore.WorkerJobs.TryExpireWorkerGrantAsync(spare, token) && await PendingAsync(spare.Job) is null &&
                    await AssignAsync(spare.Job, 0) is null, "expiry releases only unfinished work and old delivery cannot acquire a replacement");
                var replacement = await AssignAsync(spare.Job, 1) ?? throw new InvalidOperationException("Missing authorized replacement.");
                // Do not let module code stall the provider writer. Termination must win while
                // the worker is inspecting eligibility, before it spends the new attempt.
                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var resume = new ManualResetEventSlim();
                var heldActor = new FixtureActor(type: Kind)
                {
                    Withhold = _ =>
                    {
                        reached.TrySetResult();
                        if (!resume.Wait(TimeSpan.FromSeconds(7), token)) throw new TimeoutException("Predicate held a store lock.");
                        return false;
                    }
                };
                var heldAdapter = new ActorAdapter(headers, heldActor, workerStore.RootSelfIssuer,
                    rootJobHandle: workerStore.RootJobHandle, rootTimedJobClock: workerStore.ReadRootTimedJobPublicationTimeAsync);
                var heldRun = Task.Run(() => workerStore.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(replacement, replacement.Worker, heldAdapter, token), token);
                await reached.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
                Console.WriteLine("predicate held before spending replacement");
                try
                {
                    Check(replacement.AttemptNumber == 2 && replacement.Attempt != spare.Attempt && replacement.Deadline == spare.Deadline &&
                        replacement.Job == spare.Job && await workerStore.TryEnterWorkerJobAsync(replacement, token) is not null &&
                        await workerStore.WorkerJobs.StageWorkerCompletionAsync(spare, success, token) == Stage.Refused &&
                        await workerStore.WorkerJobs.StageWorkerCompletionAsync(replacement, success, token) == Stage.Staged,
                        "the exact next occurrence keeps the logical job and deadline while the spent attempt stays refused");
                    var target = new Contract.ActorRef(await PhysicalReferenceAsync(replacement));
                    await using var cursorDb = Open();
                    var cursor = postgres ? await pg.OpenJournalCursorAsync(token) : await SqliteRootAdmission.ReadSelectionCursorAsync(cursorDb, token);
                    var selection = RootSelection.SealRunning(cursor, Tenant, target.Id);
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
                    Check(!heldRun.IsCompleted, "termination committed while authored eligibility remained held");
                }
                finally { resume.Set(); }
                Check(await heldRun is null && heldActor.Entries == 0,
                    "an eligibility check released after termination cannot spend the original entry");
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
                    await coldWorker.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(a, a.Worker, coldAdapter, token) is null &&
                    await coldWorker.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(b, b.Worker, coldAdapter, token) is null &&
                    await coldWorker.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(spare, spare.Worker, coldAdapter, token) is null &&
                    await coldWorker.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(replacement, replacement.Worker, coldAdapter, token) is null &&
                    actor.Entries == 2,
                    "cold receipt replay leaves both committed results and the cancellation unchanged");
                // Only A committed three additional turns to update its header during eligibility.
                Check(await IsCommittedOutcomeAsync(a, aReference, callbackSuccess!, revision: 5) &&
                    await IsCommittedOutcomeAsync(b, bReference, callbackFailure!, revision: 2),
                    "both callback outcomes and terminal revision remain exact after cold receipt and delivery replay");

                var cutoffTarget = await StartAsync("staged-after-deadline", DeadlineFixture);
                await DriveAsync(cold, async () => await coldStore.ReadFirstRootAsync(Tenant, cutoffTarget.Id, token) is { Revision: 1 });
                var cutoffRoot = (await coldStore.ReadFirstRootAsync(Tenant, cutoffTarget.Id, token))!;
                var cutoffJob = new Identity(Tenant, 0, cutoffRoot.Actor.Id, cutoffRoot.Actor.Creation, JobKey, 0);
                var cutoff = await AssignAsync(cutoffJob, 0) ?? throw new InvalidOperationException("Missing cutoff grant.");
                var cutoffPair = await ReadCutoffPairAsync();
                Check(cutoffPair.SequenceEqual([Kinds.JobDeadline, Kinds.Job]) &&
                    await workerStore.TryEnterWorkerJobAsync(cutoff, token) is not null &&
                    await workerStore.WorkerJobs.StageWorkerCompletionAsync(cutoff, success, token) == Stage.Staged,
                    "the cutoff control saves a valid result before its original deadline");
                while (await coldStore.ReadRootTimedJobPublicationTimeAsync(token) < cutoff.Deadline)
                    await Task.Delay(20, token);
                var cutoffPage = await coldStore.WorkerJobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 1, token);
                Check(cutoff.LeaseUntil == cutoff.Deadline && cutoffPage.Grants.Length == 0 &&
                    cutoffPage.Next == cutoff.Job && await PendingAsync(cutoff.Job) == JobResultEncoding.Payload(success),
                    "a page containing only a staged result past its deadline advances without returning the result");
                Check(await workerStore.WorkerJobs.TryExpireWorkerGrantAsync(cutoff, token) &&
                    !await workerStore.WorkerJobs.TryExpireWorkerGrantAsync(cutoff, token) &&
                    await PendingAsync(cutoff.Job) is null && (await ReadCutoffPairAsync()).SequenceEqual(cutoffPair) &&
                    await AssignAsync(cutoff.Job, 1) is null,
                    "cutoff releases the saved attempt once, leaves the ordered timeout pair and refuses replacement");
                Check(await AcceptAsync(cold, coldBinding, cutoff) == ResultDisposition.Refused,
                    "the expired saved completion cannot acquire a result receipt");
                await DriveAsync(cold, () => Task.FromResult(actor.AppliedDeadline.ContainsKey(cutoffTarget.Id)));
                Check(actor.AppliedDeadline[cutoffTarget.Id] is { Result: null, Error: JobResultEncoding.DeadlineError } &&
                    (await ReadAssignmentsAsync()).Where(row => row.Actor == cutoff.Job.Actor).Select(row => row.Generation)
                        .Order().SequenceEqual([1L, 2L]),
                    "the original deadline still records and applies the runtime timeout and deletes only its assignment");
                    return 0;

                async Task<string[]> ReadCutoffPairAsync()
                {
                    await using var db = Open();
                    return await db.Database.SqlQuery<string>($"""
                        SELECT "Kind" AS "Value" FROM "elsa_engine_message" WHERE "Target" = {cutoffJob.Actor}
                            AND "Partition" = {cutoffJob.Partition} AND "InboxScope" = {EfStore.RootTimedJobScope}
                            AND "JobGeneration" = {cutoffJob.Generation} AND NOT "Done"
                        ORDER BY "Seq"
                        """).ToArrayAsync(token);
                }

                async Task<bool> IsCommittedOutcomeAsync(Grant grant, string reference, JobFinished outcome, long revision) =>
                    await coldStore.ReadFirstRootAsync(Tenant, reference, token) is
                        { Status: InstanceStatus.Finished, State: { } state } root &&
                    root.Revision == revision && root.TerminalRevision == revision &&
                    root.Actor.Id == grant.Job.Actor && root.Actor.Creation == grant.Job.Creation &&
                    Json.Read<JobFinished>(state) == outcome && (await TimedRowsAsync(grant)).Length == 0;

                async Task<EfStore.WorkerRoots> BindCallbackStoreAsync(EfStore backing)
                {
                    await backing.PrepareOwnerAsync(token);
                    return postgres ? backing.BindWorkerNode(actor.Withholds) : backing.BindSqliteWorkerNode(actor.Withholds);
                }

                async Task<JobFinished?> ExecuteAsync(Grant grant) =>
                    (await workerStore.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(grant, grant.Worker, adapter, token))?.Finished;

                async Task VerifyBindingChangedAsync(bool refuseUpdated)
                {
                    const string change = "change-worker-binding";
                    var target = new Contract.ActorRef(aReference);
                    var firstCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var secondCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var resumeFirst = new ManualResetEventSlim();
                    using var resumeSecond = new ManualResetEventSlim();
                    var observed = new List<string?>();
                    var checking = new FixtureActor(type: Kind)
                    {
                        Withhold = header =>
                        {
                            var label = header.Labels.GetValueOrDefault("binding");
                            observed.Add(label);
                            if (refuseUpdated && label == "withhold") return true;
                            if (observed.Count == 1) Hold(firstCheck, resumeFirst);
                            else if (observed.Count == 2) Hold(secondCheck, resumeSecond);
                            return false;
                        }
                    };
                    var checkingAdapter = new ActorAdapter(headers, checking, workerStore.RootSelfIssuer,
                        rootJobHandle: workerStore.RootJobHandle, rootTimedJobClock: workerStore.ReadRootTimedJobPublicationTimeAsync);
                    var before = (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor);
                    var pending = Task.Run(() => workerStore.WorkerJobs.TryExecuteQualifiedWorkerJobAsync(a, a.Worker, checkingAdapter, token), token);
                    try
                    {
                        await ChangeHeaderAsync(firstCheck.Task, refuseUpdated ? "withhold" : "another", refuseUpdated ? 2 : 3);
                        resumeFirst.Set();
                        if (!refuseUpdated)
                            await ChangeHeaderAsync(secondCheck.Task, "one-more", 4);
                    }
                    finally
                    {
                        resumeFirst.Set();
                        resumeSecond.Set();
                    }
                    Check(await pending is null && checking.Entries == 0 &&
                        observed.SequenceEqual(refuseUpdated ? [null, "withhold"] : ["withhold", "another"]) &&
                        (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor) == before,
                        refuseUpdated ? "the fresh predicate refuses entry although the stale header allowed it"
                            : "a second binding change leaves the exact grant unspent without a third eligibility evaluation");

                    async Task ChangeHeaderAsync(Task reached, string label, long revision)
                    {
                        await reached.WaitAsync(TimeSpan.FromSeconds(4), token);
                        var payload = Json.Write(label);
                        var admitted = postgres
                            ? await new PostgresRootIngress(pg, Kind, (_, _) => true, (_, _) => true).SendAsync(bound, new Contract.Target.Ref(target),
                                label, change, payload, cancellationToken: token)
                            : await sqlite.SendAsync(Tenant, target, label, change, payload, null, null, token);
                        Check(admitted.Outcome == Contract.AdmissionOutcome.Accepted, "a running carrier accepts a header change during eligibility");
                        await DriveAsync(first, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is
                            { Status: InstanceStatus.Running } current && current.Revision == revision);
                        Check(!pending.IsCompleted && (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor) == before,
                            "the owner commits the new header while the exact grant remains unspent");
                    }

                    void Hold(TaskCompletionSource reached, ManualResetEventSlim resume)
                    {
                        reached.TrySetResult();
                        if (!resume.Wait(TimeSpan.FromSeconds(7), token)) throw new TimeoutException("Predicate held a store lock.");
                    }
                }

                async Task<StagedWorkerCompletionPage?> ReadWhileWriterHeldAsync()
                {
                    Task<StagedWorkerCompletionPage> read;
                    bool completedUnderLock;
                    await using (var locked = Open())
                    await using (await locked.Database.BeginTransactionAsync(token))
                    {
                        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        read = Task.Run(() =>
                        {
                            started.TrySetResult();
                            return store.WorkerJobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 1, token);
                        }, token);
                        await started.Task.WaitAsync(token);
                        completedUnderLock = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(2), token)) == read;
                    }
                    var page = await read;
                    return completedUnderLock ? page : null;
                }

                async Task<string?> PendingAsync(Identity job)
                {
                    await using var db = Open();
                    return await db.Database.SqlQuery<string?>($"""
                        SELECT "PendingResult" AS "Value" FROM "elsa_engine_worker_assignment"
                        WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor}
                            AND "Creation" = {job.Creation} AND "Generation" = {job.Generation}
                        """).SingleOrDefaultAsync(token);
                }

                async Task<int> SetLegacyReportAsync(Grant grant, string? before, string? after)
                {
                    var job = grant.Job;
                    await using var db = Open();
                    return await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE "elsa_engine_worker_assignment" SET "PendingResult" = {after}
                        WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor}
                            AND "Creation" = {job.Creation} AND "Generation" = {job.Generation}
                            AND "Attempt" = {grant.Attempt} AND "ReceiptUntil" IS NULL
                            AND "PendingResult" IS NOT DISTINCT FROM {before}
                        """, token);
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
                        SELECT "Reference" AS "Value" FROM "elsa_engine_root"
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
                        SELECT "Reference" AS "Value" FROM "elsa_engine_root"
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
                    var selection = RootSelection.SealRunning(cursor, Tenant, target.Id);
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
                        Check(await store.SweepWorkerReceiptAsync(Tenant, token), "only the expired receipt was removed");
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
                          DELETE FROM "elsa_engine_worker_assignment"
                          WHERE "Tenant" = {Tenant} AND "Actor" = {parent.Actor.Id} AND "Generation" = {last.Generation}
                          """, token)
                        : await read.Database.ExecuteSqlInterpolatedAsync($"""
                          UPDATE "elsa_engine_worker_assignment" SET "JobKey" = {DurableKeyJson.Write("unrelated")}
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
                        SELECT coalesce(n."LeaseUntil", 0) AS "Value" FROM "elsa_engine_partition" p
                        LEFT JOIN "elsa_engine_node" n ON n."Id" = p."Owner" WHERE p."Id" = 0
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
                    // The Park opens on the result of the last job, which the actor cannot apply. The other jobs go on.
                    var brokenResult = cascadeCut == "park-attached-result";
                    var retainReceipt = brokenResult || cascadeCut == "park-attached-receipt";
                    await DriveAsync(owner, async () => (await ReadAssignmentsAsync()).Any(row =>
                        row.OriginActor == parent.Actor.Id && row.OriginCreation == parent.Actor.Creation && row.Actor != parent.Actor.Id));
                    var carrier = (await ReadAssignmentsAsync()).Single(row => row.OriginActor == parent.Actor.Id && row.Actor != parent.Actor.Id);
                    var carrierIdentity = new Identity(Tenant, carrier.Partition, carrier.Actor, carrier.Creation, JobKey, carrier.Generation);
                    Check(carrier.Slot is null && await store.TryGrantWorkerJobAsync(carrierIdentity, "free-slot-probe", 1,
                        TimeSpan.FromMinutes(2), token) is null, "the entered job holds the final slot for the exact shared origin");

                    var outcome = new JobFinished(jobs[^1].Key, "{\"ok\":true}", null);
                    if (brokenResult)
                    {
                        Check(await store.CommitWorkerJobResultAsync(grant!, outcome, owner.Fences.Single(), TimeSpan.FromSeconds(35),
                            TimeSpan.FromMinutes(2), token) == ResultDisposition.Accepted, "the owner accepts a result that the actor cannot apply");
                        rows = [.. rows.Where(row => row.JobGeneration != last.Generation)];
                        entered = await ReadOwnAssignmentsAsync();
                    }
                    else
                        Check((await SendAsync("park-cascade", "park-cascade", null)).Outcome == Contract.AdmissionOutcome.Accepted,
                            "ordinary unrelated input was admitted to the attached actor");
                    await DriveAsync(owner, async () => await store.ReadFirstRootAsync(Tenant, target.Id, token) is { ParkAt: not null });
                    var parked = (await store.ReadFirstRootAsync(Tenant, target.Id, token))!;
                    var protectedRows = await ProtectedAsync();
                    Check(parked is { Status: InstanceStatus.Faulted, TerminalRevision: null, Revision: 3 } &&
                        parked.Jobs == parent.Jobs && parked.Children == parent.Children && (await TimedAsync(read)).SequenceEqual(rows) &&
                        (await ReadOwnAssignmentsAsync()).SequenceEqual(entered) && protectedRows.SequenceEqual(rows.Select(row => row.Id).Order(StringComparer.Ordinal)),
                        "ordinary Park keeps exact timed rows, protections and the entered grant");
                    if (retainReceipt && !brokenResult)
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
                        SELECT "ParkRevision" AS "Value" FROM "elsa_engine_actor" WHERE "Id" = {parent.Actor.Id}
                        """).SingleAsync(token);
                    var cursor = postgres ? await pg.OpenJournalCursorAsync(token) : await SqliteRootAdmission.ReadSelectionCursorAsync(read, token);
                    var selection = RootSelection.SealPark(cursor, Tenant, target.Id, parkRevision, parked.ParkAt!.Value);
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

                        var result = await backing.CommitAsync(batch, ct);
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
                                SELECT "Id" AS "Partition", "Epoch", "Position" FROM "elsa_engine_partition" WHERE "Id" = {grant!.Job.Partition}
                                """).SingleAsync(token);
                            Check(currentFence.Epoch == writer.EpochOf(currentFence.Partition) &&
                                await backing.CommitWorkerJobResultAsync(grant, outcome, currentFence, TimeSpan.FromSeconds(35),
                                    TimeSpan.FromMinutes(2), token) == ResultDisposition.Refused,
                                "late success with the current physical fence cannot resurrect the run");
                        }
                        Check(await store.WorkerJobs.TryRenewWorkerGrantAsync(grant!, TimeSpan.FromMinutes(2), token) is null,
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
                    if (rollback)
                    {
                        try { await DriveAsync(owner, () => Task.FromResult(opened)); }
                        catch (StoreException error) when (rolledBack && !opened &&
                            error.ToString().Contains(Injected, StringComparison.Ordinal)) { }
                        catch (InvalidOperationException) when (rolledBack && !opened && !owner.Owns) { }
                        Check(rolledBack && !opened, "the operator transaction rolled back before a terminal checkpoint");
                        var heldUntil = await read.Database.SqlQuery<long>($"""
                            SELECT coalesce(n."LeaseUntil", 0) AS "Value" FROM "elsa_engine_partition" p
                            LEFT JOIN "elsa_engine_node" n ON n."Id" = p."Owner" WHERE p."Id" = 0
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
                        // The consumed result takes the first position of the first page.
                        var settled = brokenResult && settledJobs > 0 ? settledJobs - 1 : settledJobs;
                        var live = rows.Where(row => row.JobGeneration >= settled).ToArray();
                        Check((await TimedAsync(read)).SequenceEqual(live) &&
                            (await ProtectedAsync()).SequenceEqual(live.Select(row => row.Id).Order(StringComparer.Ordinal)) &&
                            (await ReadOwnAssignmentsAsync()).SequenceEqual(entered.Where(row => row.Generation >= settled || row.ReceiptUntil is not null)),
                            $"exact protected timed and assignment suffix after {settledJobs} logical jobs");
                        if (sentChildren is { } sent)
                        {
                            var dispatched = await read.Database.SqlQuery<string>($"""
                                SELECT "Target" AS "Value" FROM "elsa_engine_message"
                                WHERE "Sender" = {parent.Actor.Id} AND "Kind" = {Kinds.Terminate} ORDER BY "Seq"
                                """).ToArrayAsync(token);
                            Check(dispatched.SequenceEqual(children.Take(sent).Select(child => child.Id)), "exact ordered descendant commands");
                        }
                    }

                    async Task<string[]> ProtectedAsync() => (await read.Database.SqlQuery<string>($"""
                        SELECT "Id" AS "Value" FROM "elsa_engine_protected_timed_job" WHERE "Actor" = {parent.Actor.Id}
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
                        SELECT "Target" AS "Value" FROM "elsa_engine_message"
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
                    SELECT "Id", "Kind", "Seq", "Due", "JobGeneration", "Payload" FROM "elsa_engine_message"
                    WHERE "Target" = {parent.Actor.Id} AND "InboxScope" = {EfStore.RootTimedJobScope} AND NOT "Done" ORDER BY "Seq"
                    """).ToArrayAsync(token);
                Task<CascadeLedger[]> LedgerAsync() => read.Database.SqlQuery<CascadeLedger>($"""
                    SELECT "Revision", "Cursor" FROM "elsa_engine_child_cascade" WHERE "Reference" = {target.Id}
                    """).ToArrayAsync(token);
                Task<string> ControlAsync() => read.Database.SqlQuery<string>($"""
                    SELECT "Id" AS "Value" FROM "elsa_engine_message"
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
            return 0;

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
                var selection = RootSelection.SealRunning(cursor, Tenant, target.Id);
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
                    await store.TryEnterWorkerJobAsync(ended, token) is null && !await store.WorkerJobs.TryExpireWorkerGrantAsync(ended, token),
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

                Task<Grant?> RenewAsync(Grant grant, TimeSpan duration) => store.WorkerJobs.TryRenewWorkerGrantAsync(grant, duration, token);
                async Task<AdmissionRow> RowAsync(Grant grant) => (await ReadAssignmentsAsync()).Single(row => row.Actor == grant.Job.Actor);
                async Task WaitForLeaseAsync(Grant grant)
                {
                    while (await store.ReadRootTimedJobPublicationTimeAsync(token) < grant.LeaseUntil)
                        await Task.Delay(20, token);
                }

                Check(await RenewAsync(a, TimeSpan.FromMilliseconds(1)) == a && (await RowAsync(a)).EnteredAt is null,
                    "a grant can renew before its job starts");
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
                    expiry = await ObserveBlockedAttemptAsync(() => store.WorkerJobs.TryExpireWorkerGrantAsync(winning, token));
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
                            SELECT "Actor" AS "Value" FROM "elsa_engine_worker_assignment"
                            WHERE "Tenant" = {losing.Job.Tenant} AND "Actor" = {losing.Job.Actor}
                            FOR UPDATE
                            """).ToArrayAsync(token);
                    Check(await store.ReadRootTimedJobPublicationTimeAsync(token) < losing.LeaseUntil,
                        "the competing provider lock begins while the old assignment is still eligible");
                    delayed = await ObserveBlockedAttemptAsync(() => RenewAsync(losing, extension));
                    await WaitForLeaseAsync(losing);
                }
                Check(await delayed is null && await store.WorkerJobs.TryExpireWorkerGrantAsync(losing, token) &&
                    !await store.WorkerJobs.TryExpireWorkerGrantAsync(losing, token), "a renewal reading the clock after its lock sees actual expiry");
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
                                AND wait_event_type='Lock' AND cardinality(pg_blocking_pids(pid))>0 AND query LIKE 'SELECT i."Status", i."Retired"%') AS "Value"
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
                        await store.WorkerJobs.TryRenewWorkerGrantAsync(a, TimeSpan.FromMilliseconds(1), token) == a &&
                        (await ReadAssignmentsAsync()).Single(row => row.Actor == a.Job.Actor) == before,
                        "a job that has started keeps its grant while the workflow is suspended");
                Check(await store.ReadRootTimedJobPublicationTimeAsync(token) < a.LeaseUntil && !await store.WorkerJobs.TryExpireWorkerGrantAsync(a, token) &&
                    await store.TryEnterWorkerJobAsync(a, token) is null && await SettleAsync(a) == ResultDisposition.Refused,
                    "suspension disallows entry and result delivery without expiring a valid worker lease early");
                while (await store.ReadRootTimedJobPublicationTimeAsync(token) < a.LeaseUntil) await Task.Delay(20, token);
                Check(await store.WorkerJobs.TryExpireWorkerGrantAsync(a, token) && !await store.WorkerJobs.TryExpireWorkerGrantAsync(a, token),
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
                Check(await store.WorkerJobs.TryExpireWorkerGrantAsync(refill!, token), "the temporary sibling grant releases capacity before resume");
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
                    SELECT "Kind", "Payload" FROM "elsa_engine_message" WHERE "Target" = {job.Actor} AND "Partition" = {job.Partition}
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
                    !await backing.WorkerJobs.TryExpireWorkerGrantAsync(lost, token), "a live entered worker's lease cannot be invalidated early");
                while (await backing.ReadRootTimedJobPublicationTimeAsync(token) < lost.LeaseUntil) await Task.Delay(20, token);
                Check(await backing.WorkerJobs.TryExpireWorkerGrantAsync(lost, token) && !await backing.WorkerJobs.TryExpireWorkerGrantAsync(lost, token) &&
                    await backing.TryEnterWorkerJobAsync(lost, token) is null,
                    "the provider lease invalidates the attempt and releases its slot once without replaying it");
                var next = await backing.TryGrantWorkerJobAsync(identity, "replacement-worker", 2, TimeSpan.FromMinutes(1), token);
                Check(next is not null && next.Job == lost.Job && next.Origin == lost.Origin && next.Deadline == lost.Deadline &&
                    next.AttemptNumber == lost.AttemptNumber + 1 && next.Attempt != lost.Attempt && next.Slot == lost.Slot &&
                    !await backing.WorkerJobs.TryExpireWorkerGrantAsync(lost, token) && await backing.TryEnterWorkerJobAsync(lost, token) is null &&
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
                    !await backing.SweepWorkerReceiptAsync(Tenant, token),
                    "an identical lost reply replays while changes are refused and early cleanup keeps the acknowledgement");
                while (await backing.ReadRootTimedJobPublicationTimeAsync(token) < accepted.ReceiptUntil!.Value) await Task.Delay(20, token);
                Check(await SettleAsync(healthy, success) == ResultDisposition.Refused &&
                    await backing.SweepWorkerReceiptAsync(Tenant, token) && !await backing.SweepWorkerReceiptAsync(Tenant, token) &&
                    (await TimedRowsAsync(healthy)).SequenceEqual([Kinds.JobFinished]),
                    "expiry refuses even before cleanup and the cleanup cannot discard the pending result");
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
                    SELECT "Reference" AS "Value" FROM "elsa_engine_root" WHERE "Actor" = {grant.Job.Actor}
                        AND "Tenant" = {grant.Job.Tenant} AND "Creation" = {grant.Job.Creation}
                    """).SingleAsync(token);
            }

            async Task<string[]> TimedRowsAsync(Grant grant)
            {
                await using var db = Open();
                return await db.Database.SqlQuery<string>($"""
                    SELECT "Kind" AS "Value" FROM "elsa_engine_message" WHERE "Target" = {grant.Job.Actor}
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
                var selection = RootSelection.SealTerminal(cursor, Tenant, actor.Id, ended.TerminalRevision!.Value, ended.TerminalAt!.Value);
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
                              AND wait_event_type='Lock' AND cardinality(pg_blocking_pids(pid))>0 AND query LIKE 'UPDATE elsa_engine_worker_assignment%') AS "Value"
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
                        "Slot", "Worker", "Attempt", "LeaseUntil", "AttemptNumber", "EnteredAt", "ReceiptUntil" FROM "elsa_engine_worker_assignment" WHERE "Tenant" = {Tenant}
                    """).ToArrayAsync(token);
            }

            async Task<Worker> TakeAsync(EfStore backing, IKernelStore writer, string node, Func<long>? monotonic = null, Action? afterCutoff = null,
                TimeSpan? lease = null)
            {
                await backing.PrepareOwnerAsync(token);
                var roots = postgres ? backing.BindWorkerNode(actor.Withholds) : backing.BindSqliteWorkerNode(actor.Withholds);
                var adapter = new ActorAdapter(backing.WorkerHeaders(roots), actor, backing.RootSelfIssuer,
                    rootJobHandle: backing.RootJobHandle, rootTimedJobClock: backing.ReadRootTimedJobPublicationTimeAsync);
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
        private DbTransaction? _transaction;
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
            if (entry.Value is CommandEventData { Command: var command } &&
                command.CommandText.Contains("\"ReceiptResult\"", StringComparison.Ordinal) && Interlocked.Exchange(ref _armed, 0) != 0)
            {
                _transaction = command.Transaction;
                if (_loss != "kill-after") WaitAtCut();
                if (_loss == "loss-before") throw new StoreException(Failure.Unknown, "Injected loss before the qualified settlement commit.");
            }
            else if (_loss is "loss-after" or "kill-after" && entry.Key == RelationalEventId.TransactionCommitted.Name &&
                entry.Value is TransactionEndEventData committed && committed.Transaction == _transaction)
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

    private sealed record RetryState(int FailedAttempts, long? AvailableAt, int? Slot, long? EnteredAt);

    private sealed record AdmissionRow(int Partition, string Actor, long Creation, long Generation, string JobKey, long Deadline,
        int OriginPartition, string OriginActor, long OriginCreation, int? Slot, string? Worker, string? Attempt, long? LeaseUntil, int AttemptNumber, long? EnteredAt, long? ReceiptUntil);

    private static void Check(bool success, string witness)
    {
        if (!success) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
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
        internal TaskCompletionSource GrantWritten { get; private set; } = NewSignal();
        internal TaskCompletionSource ReleaseGrant { get; private set; } = NewSignal();

        internal void Reset() => (GrantWritten, ReleaseGrant) = (NewSignal(), NewSignal());
        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (AbortAdmission && command.CommandText.StartsWith("INSERT INTO \"elsa_engine_worker_assignment\"", StringComparison.Ordinal))
            {
                Check(command.Transaction is not null && result == 1, "the queued record is written inside the real checkpoint transaction");
                AbortAdmission = false;
                throw new InvalidOperationException(Injected);
            }
            if (AbortRemoval && command.CommandText.StartsWith("DELETE FROM \"elsa_engine_worker_assignment\"", StringComparison.Ordinal))
            {
                Check(command.Transaction is not null && result == 1, "terminal grant removal is staged inside the fenced checkpoint transaction");
                AbortRemoval = false;
                throw new InvalidOperationException(Injected);
            }
            if (AbortResult && command.UpdatesWorkerJob("ReceiptUntil"))
            {
                Check(command.Transaction is not null && result == 1, "the receipt and released slot are staged inside the fenced result transaction");
                AbortResult = false;
                throw new InvalidOperationException(Injected);
            }
            if (LoseResultAcknowledgement && result == 1 && command.UpdatesWorkerJob("ReceiptUntil"))
            {
                LoseResultAcknowledgement = false;
                transaction.DropAcknowledgement = true;
            }
            if (HoldRenewal && command.UpdatesWorkerJob("LeaseUntil") && !command.UpdatesWorkerJob("Slot"))
            {
                HoldRenewal = false;
                Check(command.Transaction is not null && result == 1, "the renewal has staged its exact store row");
                GrantWritten.SetResult();
                await ReleaseGrant.Task.WaitAsync(cancellationToken);
            }
            if (HoldGrant && command.UpdatesWorkerJob("Slot") &&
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

    private sealed class FixtureActor(bool callbackArguments = false, string type = Kind) : Contract.IActorType
    {
        private bool _holdWithholdsAfterTurn;
        internal Action? HoldWithholds { get; set; }
        internal Func<Contract.ActorHeader, bool>? Withhold { get; init; }
        internal Func<Contract.IJob, CancellationToken, ValueTask<object?>>? QualifiedCallback { get; set; }
        internal int Entries { get; private set; }
        internal Dictionary<string, JobFinished> Applied { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, JobFinished> AppliedDeadline { get; } = new(StringComparer.Ordinal);
        public string Type => type;
        public bool Withholds(Contract.ActorHeader header)
        {
            if (_holdWithholdsAfterTurn) HoldWithholds?.Invoke();
            return Withhold?.Invoke(header) == true;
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
            if (turn.Inbox is [{ Kind: "change-worker-binding", Payload: { } binding }])
            {
                var labels = turn.Header.Labels.ToDictionary(StringComparer.Ordinal);
                labels["binding"] = Json.Read<string>(binding)!;
                turn.SetHeader(turn.Header.TypeData, labels);
                return ValueTask.CompletedTask;
            }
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
                else if (turn.Inbox is [{ Kind: "park-cascade" or Contract.Kinds.JobFinished }]) throw new InvalidOperationException("Diagnostic attached Park.");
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
                var timeout = TimeSpan.FromMinutes(2);
                turn.StartJob(JobKey, callbackArguments && turn.Header.TypeData == "carrier" ? CallbackArguments : null, timeout);
                turn.State = Json.Write(checked(turn.Now + (long)timeout.TotalMilliseconds));
            }
            return ValueTask.CompletedTask;
        }
    }
}
