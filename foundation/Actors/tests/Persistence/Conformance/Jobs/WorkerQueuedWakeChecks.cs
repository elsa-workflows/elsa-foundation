using System.Collections.Concurrent;
using Elsa.Actors.Jobs;
using Elsa.Actors.Metrics;
using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.Conformance.Jobs;

public static partial class WorkerStagedWakeChecks
{
    public delegate ActorJobHost CreateScheduleHost(string tenant, string model, Contract.IActorType actor,
        ConcurrentQueue<string?> states, TaskCompletionSource<JobOffer> offered, Func<JobSource, Contract.ActorRef, bool> current);

    public static async Task<int> RunQueuedWakeAsync(CreateScheduleHost createHost)
    {
        await VerifyHandlerStopsWithoutDatabaseAsync();
        await VerifySweepsWithoutDatabaseAsync(1024);
        await VerifySweepsWithoutDatabaseAsync(128);
        await VerifySweepsWithoutDatabaseAsync(128, onlyBrokenPartition: 3);
        await VerifyHandedInResultsAsync();
        await VerifyOwnJobsAsync();
        await VerifyReservationsPerPoolAsync();
        await VerifyQueueWatchAsync();
        await VerifyJobWithoutCodeAsync();
        await VerifyOriginRefillAsync();
        await VerifySlotsWithAnotherSchedulerAsync();
        await VerifyOfferedScheduleAsync(createHost);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var token = budget.Token;
        var store = new SaturatedStore();
        var actor = new Actor(store.InvokeAsync);
        var adapter = new ActorAdapter(new Headers(), actor, store.WorkerIssuer, key => key);
        var errors = new ConcurrentQueue<Exception>();
        var stopChecks = 0;
        var pump = CheckJobWorkers.For(Tenant, actor, store.RouteAsync, TimeSpan.FromMilliseconds(300));
        // The entire witness completes before periodic discovery can mask a lost hint.
        var loop = pump.RunAsync(store, adapter, store.AcceptAsync, 8, store.Owns, IsStopping, errors.Enqueue, TimeSpan.FromMinutes(1), stop.Token);
        try
        {
            await store.StartupScan.Task.WaitAsync(token);
            var notify = Volatile.Read(ref adapter.WakeQueued) ?? throw Unexpected();
            store.Admit(1, "a", "b", "guard-0", "guard-1");
            store.Admit(2, "at-capacity", "c");
            notify(1);
            notify(2);
            store.ReleaseStartup.TrySetResult();
            await Task.WhenAll(store.EnteredA.Task, store.EnteredB.Task, store.RenewalHeld.Task).WaitAsync(token);
            store.ReleaseGuards();
            store.CompleteB.TrySetResult();
            await store.AppliedB.Task.WaitAsync(token);
            var beforeHold = Volatile.Read(ref stopChecks);
            await Task.Delay(TimeSpan.FromMilliseconds(150), token);
            // There is already a retained mark for C after the first wake was consumed.
            notify(2);
            await Task.Delay(TimeSpan.FromMilliseconds(150), token);
            Check(store.Reads(2) == 0 && !store.Grants.Contains("c") && !store.ReleaseRenewal.Task.IsCompleted &&
                  Volatile.Read(ref stopChecks) - beforeHold < 64,
                "the full pump waits without scanning C or spinning while B's renewal holds the slot");
            store.ReleaseRenewal.TrySetResult();
            try { await store.EnteredC.Task.WaitAsync(TimeSpan.FromSeconds(3), token); }
            catch (TimeoutException)
            {
                throw new InvalidOperationException($"No capacity wake reached C after renewal exit. C pages {store.Reads(2)}, broad scans {store.QueuedScans}.");
            }
            Check(store.Reads(2) == 1 && store.QueuedScans == 1 && store.Grants.ToArray() is ["a", "b", "c"] or ["b", "a", "c"],
                "C takes the freed slot on the retained hint without another notification or broad scan");
            Check(!store.ReadSaturatedDispatch, "a full origin skips dispatch lookup without hiding the next eligible origin");
            store.CompleteC.TrySetResult();
            await store.AppliedC.Task.WaitAsync(token);

            store.Withdraw(3);
            store.Admit(3, "elsewhere");
            notify(3);
            await store.StagedElsewhere.Task.WaitAsync(token);
            store.Admit(4, "refused");
            notify(4);
            await store.RefusedRoute.Task.WaitAsync(token);
            var beforeRefusal = Volatile.Read(ref stopChecks);
            await Task.Delay(TimeSpan.FromMilliseconds(200), token);
            Check(store.Reads(3) == 1 && store.Reads(4) == 1 && store.QueuedScans == 1 && store.Grants.Count == 4 &&
                  Volatile.Read(ref stopChecks) - beforeRefusal < 64,
                "a job of a partition owned elsewhere runs here, and a refused route neither grants nor reschedules its own scan");

            store.Admit(5, "stop");
            notify(5);
            await store.StopRouteHeld.Task.WaitAsync(token);
            stop.Cancel();
            await store.StopRouteCancelled.Task.WaitAsync(token);
            await loop.WaitAsync(token);
            Check(Volatile.Read(ref adapter.WakeQueued) is null && store.Grants.Count == 4 && errors.IsEmpty,
                "shutdown detaches the notifier and returns while the cancelled route is still held");
            store.ReleaseStopRoute.TrySetResult();
            await store.StopRouteReturned.Task.WaitAsync(token);
            notify(5);
            Check(store.Reads(5) == 1 && store.Grants.Count == 4 && actor.Entries == 4 &&
                  store.Applications.ToArray() is ["b", "c"], "a late route and the detached notification cannot grant, and the result of the partition owned elsewhere stays for its owner");
            return 0;
        }
        finally
        {
            stop.Cancel();
            store.ReleaseStartup.TrySetResult();
            store.ReleaseGuards();
            store.ReleaseRenewal.TrySetResult();
            store.ReleaseStopRoute.TrySetResult();
            await loop;
        }

        bool IsStopping()
        {
            Interlocked.Increment(ref stopChecks);
            return stop.IsCancellationRequested;
        }
    }

    private static async Task VerifyOriginRefillAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var token = budget.Token;
        var store = new SaturatedStore();
        var actor = new Actor(store.InvokeAsync);
        var adapter = new ActorAdapter(new Headers(), actor, store.WorkerIssuer, key => key);
        var errors = new ConcurrentQueue<Exception>();
        var pump = CheckJobWorkers.For(Tenant, actor, store.RouteAsync, jobsPerWorkflow: 1);
        var loop = pump.RunAsync(store, adapter, store.AcceptAsync, 8, store.Owns, () => stop.IsCancellationRequested,
            errors.Enqueue, TimeSpan.FromMinutes(1), stop.Token);
        try
        {
            await store.StartupScan.Task.WaitAsync(token);
            var notify = Volatile.Read(ref adapter.WakeQueued) ?? throw Unexpected();
            store.Admit(2, "c");
            notify(2);
            store.ReleaseStartup.TrySetResult();
            await store.EnteredC.Task.WaitAsync(token);
            // Capture the full origin and hold that page across settlement. No periodic tick or
            // additional enqueue can wake the sibling after this last notification.
            store.AdmitSibling();
            notify(2);
            await store.FullPage.Task.WaitAsync(token);
            store.CompleteC.TrySetResult();
            await store.AppliedC.Task.WaitAsync(token);
            store.ReleasePage.TrySetResult();
            await store.AppliedSibling.Task.WaitAsync(token);
            Check(!store.ReadSaturatedDispatch && store.QueuedScans == 1 && store.Reads(2) >= 3 &&
                store.Grants.ToArray() is ["c", "sibling"] && store.Applications.ToArray() is ["c", "sibling"] &&
                actor.Entries == 2 && errors.IsEmpty,
                "settlement wakes the same origin after a full snapshot and grants the sibling once from a fresh page");
        }
        finally
        {
            stop.Cancel();
            store.ReleaseStartup.TrySetResult();
            store.ReleasePage.TrySetResult();
            await loop;
        }
    }

    /// <summary>A host leaves a job whose code it does not have to another host, and counts it.</summary>
    private static async Task VerifyJobWithoutCodeAsync()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var store = new SaturatedStore();
        store.Admit(1, "unknown");
        store.ReleaseStartup.TrySetResult();
        var adapter = new ActorAdapter(new Headers(), new Actor(), store.WorkerIssuer, key => key);
        var errors = new ConcurrentQueue<Exception>();
        var skipped = EngineMetrics.SkippedJobs.Count;
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pump = new JobWorkers([Tenant], stateForActorType: null, (_, _) =>
        {
            asked.TrySetResult();
            return ValueTask.FromResult<JobRoute?>(null);
        }, jobsPerHost: 1, jobsPerWorkflow: 2);
        var loop = pump.RunAsync(store, adapter, store.AcceptAsync, 8, store.Owns, () => stop.IsCancellationRequested,
            errors.Enqueue, TimeSpan.FromMinutes(1), stop.Token);
        try
        {
            await asked.Task.WaitAsync(stop.Token);
            while (EngineMetrics.SkippedJobs.Count == skipped) await Task.Delay(TimeSpan.FromMilliseconds(20), stop.Token);
            Check(store.Grants.IsEmpty && errors.IsEmpty, "a job without code on this host stays in the queue");
        }
        finally
        {
            stop.Cancel();
            await loop;
        }
    }

    /// <summary>A job that the pickup runs itself and one that another scheduler starts share the slots of the host.</summary>
    private static async Task VerifySlotsWithAnotherSchedulerAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var token = budget.Token;
        var store = new SaturatedStore();
        store.ReleaseStartup.TrySetResult();
        store.ReleaseRenewal.TrySetResult();
        var actor = new Actor(store.InvokeAsync);
        var adapter = new ActorAdapter(new Headers(), actor, store.WorkerIssuer, key => key);
        var errors = new ConcurrentQueue<Exception>();
        // Without a name, a job is not offered.
        var pump = new JobWorkers([Tenant], stateForActorType: null, (_, _) => ValueTask.FromResult<JobRoute?>(new(actor)), jobsPerHost: 1, jobsPerWorkflow: 2,
            offer: (_, _) => throw Unexpected());
        var loop = pump.RunAsync(store, adapter, store.AcceptAsync, 8, store.Owns, () => stop.IsCancellationRequested,
            errors.Enqueue, TimeSpan.FromMinutes(1), stop.Token);
        try
        {
            await store.StartupScan.Task.WaitAsync(token);
            var offered = pump.RunOfferedAsync(new OfferedWorkerJob(Job(1, "b"), "attempt-b").ToReference(), token);
            await store.EnteredB.Task.WaitAsync(token);
            store.Admit(2, "c");
            Volatile.Read(ref adapter.WakeQueued)!(2);
            await Task.Delay(TimeSpan.FromMilliseconds(200), token);
            Check(store.Reads(2) == 1 && store.Grants.ToArray() is ["b"], "a job of the pickup waits for the slot of the job that the scheduler started");
            store.CompleteB.TrySetResult();
            await offered.WaitAsync(token);
            await store.EnteredC.Task.WaitAsync(token);
            store.CompleteC.TrySetResult();
            await store.AppliedC.Task.WaitAsync(token);
            Check(errors.IsEmpty, "the pickup starts its job once the other one has ended");
        }
        finally
        {
            stop.Cancel();
            await loop;
        }
    }

    private static async Task VerifyOfferedScheduleAsync(CreateScheduleHost createHost)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = stop.Token;
        var store = new SaturatedStore();
        store.Admit(1, "scheduled");
        store.ReleaseStartup.TrySetResult();
        var actor = new Actor();
        var adapter = new ActorAdapter(new Headers(), actor, store.WorkerIssuer, key => key);
        var errors = new ConcurrentQueue<Exception>();
        var offered = new TaskCompletionSource<JobOffer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var states = new ConcurrentQueue<string?>();
        var owners = new ConcurrentQueue<string>();
        var owner = "first";
        var pump = createHost(Tenant, Model, actor, states, offered, (job, reference) =>
        {
            owners.Enqueue(owner);
            return owner == "first" && job == new JobSource(Tenant, 1, "scheduled") && reference.Id == Binding.Reference;
        }).Workers;
        var loop = pump.RunAsync(store, adapter, store.AcceptAsync, 8, store.Owns, () => stop.IsCancellationRequested,
            errors.Enqueue, TimeSpan.FromMinutes(1), token);
        try
        {
            var offer = await offered.Task.WaitAsync(token);
            Check(offer.Name == "publish" && OfferedWorkerJob.Read(offer.Reference).Job == Job(1, "scheduled") &&
                store.Grants.ToArray() is ["scheduled"], "the current schedule gets one offer for the exact job");
            owner = "replacement";
            var refused = false;
            try { await pump.RunOfferedAsync(offer.Reference, token); }
            catch (InvalidOperationException error) when (error.Message.Contains("does not have the code", StringComparison.Ordinal)) { refused = true; }
            Check(states.ToArray() is ["at offer", "at pickup"] && owners.ToArray() is ["first", "replacement"],
                "the offered job reads the schedule state and checks ownership again at pickup");
            Check(refused && store.Grants.ToArray() is ["scheduled"] && actor.Entries == 0 && errors.IsEmpty,
                "after replacement the offer gets no execution grant and the actor does not run");
        }
        finally
        {
            stop.Cancel();
            await loop;
        }
    }

    private sealed class SaturatedStore : IWorkerJobStore
    {
        public Task<WorkerJobCount> CountWorkerJobsAsync(JobQueue queue, int limit, int? jobsPerWorkflow, CancellationToken token) =>
            Task.FromResult(new WorkerJobCount(0, 0));

        private readonly ConcurrentDictionary<WorkerJobIdentity, byte> _queued = new();
        private readonly ConcurrentDictionary<WorkerJobIdentity, WorkerJobGrant> _entered = new();
        private readonly ConcurrentDictionary<WorkerJobIdentity, WorkerJobGrant> _staged = new();
        private readonly ConcurrentDictionary<int, int> _reads = new();
        private readonly TaskCompletionSource _releaseGuards = Gate();
        private int _queuedScans;
        private int _withdrawn = -1;
        internal bool ReadSaturatedDispatch { get; private set; }
        internal int QueuedScans => Volatile.Read(ref _queuedScans);
        internal ConcurrentQueue<string> Grants { get; } = new();
        internal ConcurrentQueue<string> Applications { get; } = new();
        internal ConcurrentQueue<string> Returned { get; } = new();
        internal TaskCompletionSource StartupScan { get; } = Gate();
        internal TaskCompletionSource ReleaseStartup { get; } = Gate();
        internal TaskCompletionSource EnteredA { get; } = Gate();
        internal TaskCompletionSource EnteredB { get; } = Gate();
        internal TaskCompletionSource EnteredC { get; } = Gate();
        internal TaskCompletionSource RenewalHeld { get; } = Gate();
        internal TaskCompletionSource ReleaseRenewal { get; } = Gate();
        internal TaskCompletionSource CompleteB { get; } = Gate();
        internal TaskCompletionSource CompleteC { get; } = Gate();
        internal TaskCompletionSource AppliedB { get; } = Gate();
        internal TaskCompletionSource AppliedC { get; } = Gate();
        internal ConcurrentQueue<string> StartedReads { get; } = new();
        internal TaskCompletionSource FullPage { get; } = Gate();
        internal TaskCompletionSource ReleasePage { get; } = Gate();
        internal TaskCompletionSource AppliedSibling { get; } = Gate();
        internal void AdmitSibling() => _queued[Job(2, "c") with { Key = "sibling", Generation = 1 }] = 0;
        internal TaskCompletionSource StagedElsewhere { get; } = Gate();
        internal TaskCompletionSource RefusedRoute { get; } = Gate();
        internal TaskCompletionSource StopRouteHeld { get; } = Gate();
        internal TaskCompletionSource StopRouteCancelled { get; } = Gate();
        internal TaskCompletionSource ReleaseStopRoute { get; } = Gate();
        internal TaskCompletionSource StopRouteReturned { get; } = Gate();
        public FoundationSelfIssuer WorkerIssuer { get; } = new(value => value);

        internal bool Owns(int scope) => scope != Volatile.Read(ref _withdrawn);
        internal void Withdraw(int scope) => Volatile.Write(ref _withdrawn, scope);
        internal int Reads(int scope) => _reads.GetValueOrDefault(scope);
        internal void Admit(int scope, params string[] keys)
        {
            foreach (var key in keys) _queued[Job(scope, key)] = 0;
        }

        internal void ReleaseGuards()
        {
            _queued.TryRemove(Job(1, "guard-0"), out _);
            _queued.TryRemove(Job(1, "guard-1"), out _);
            _releaseGuards.TrySetResult();
        }

        internal async ValueTask<bool> RouteAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
        {
            switch (dispatch.Queued.Job.Key)
            {
                case "guard-0" or "guard-1":
                    // Extra bounded candidates keep the pump in scope 1 until both eligible routes resolve.
                    await _releaseGuards.Task.WaitAsync(token);
                    return false;
                case "refused":
                    RefusedRoute.TrySetResult();
                    return false;
                case "stop":
                    using (token.Register(() => StopRouteCancelled.TrySetResult()))
                    {
                        StopRouteHeld.TrySetResult();
                        await ReleaseStopRoute.Task;
                    }
                    StopRouteReturned.TrySetResult();
                    return true;
                default:
                    return true;
            }
        }

        internal async ValueTask<object?> InvokeAsync(Contract.IJob job, CancellationToken token)
        {
            if (job.Key == "a")
            {
                EnteredA.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            else if (job.Key == "b")
            {
                EnteredB.TrySetResult();
                await CompleteB.Task.WaitAsync(token);
            }
            else if (job.Key == "c")
            {
                EnteredC.TrySetResult();
                await CompleteC.Task.WaitAsync(token);
            }
            return job.Key;
        }

        public async Task<int[]> ReadWorkerScopesAsync(string tenant, int[] scopes, WorkerScan scan, CancellationToken token)
        {
            if (scan == WorkerScan.Assigned) return [];
            if (scan == WorkerScan.Staged) return scopes.Where(scope => _staged.Keys.Any(job => job.Partition == scope)).ToArray();
            var present = scopes.Where(scope => _queued.Keys.Any(job => job.Partition == scope)).ToArray();
            if (Interlocked.Increment(ref _queuedScans) == 1)
            {
                StartupScan.TrySetResult();
                await ReleaseStartup.Task.WaitAsync(token);
            }
            return present;
        }

        public async Task<QueuedWorkerJobPage> ReadQueuedWorkerJobsAsync(JobQueue queue, int partition, WorkerJobIdentity? after,
            int limit, CancellationToken token)
        {
            _reads.AddOrUpdate(partition, 1, (_, count) => count + 1);
            var page = new QueuedWorkerJobPage(_queued.Keys.Where(job => job.Partition == partition &&
                    (after is null || StringComparer.Ordinal.Compare(job.Actor, after.Actor) > 0))
                .OrderBy(job => job.Actor, StringComparer.Ordinal).Select(job =>
                    new QueuedWorkerJob(job, 0, job.Key == "at-capacity" ? 2 :
                        job.Key == "sibling" && !AppliedC.Task.IsCompleted ? 1 : 0)).ToArray(), null);
            if (page.Jobs is [{ Job.Key: "sibling", OccupiedSlots: 1 }])
            {
                FullPage.TrySetResult();
                await ReleasePage.Task.WaitAsync(token);
            }
            return page;
        }

        public Task<QueuedWorkerDispatch?> ReadQueuedWorkerDispatchAsync(QueuedWorkerJob candidate, string? stateForActorType, CancellationToken token)
        {
            if (candidate.OccupiedSlots > 0)
            {
                ReadSaturatedDispatch = true;
                return Task.FromResult<QueuedWorkerDispatch?>(null);
            }
            return Task.FromResult<QueuedWorkerDispatch?>(_queued.ContainsKey(candidate.Job)
                ? new(candidate, Model, null, candidate.Job.Key, Binding, Deadline, stateForActorType == Model ? "at offer" : null) : null);
        }

        public Task<WorkerJobGrant?> TryGrantDispatchedWorkerJobAsync(QueuedWorkerDispatch dispatch, string worker,
            int limit, TimeSpan lease, CancellationToken token)
        {
            if (!_queued.TryRemove(dispatch.Queued.Job, out _)) return Task.FromResult<WorkerJobGrant?>(null);
            return Grant(dispatch.Queued.Job, worker);
        }

        private Task<WorkerJobGrant?> Grant(WorkerJobIdentity job, string worker)
        {
            Grants.Enqueue(job.Key);
            return Task.FromResult<WorkerJobGrant?>(new(job, new(job.Tenant, job.Partition, job.Actor, job.Creation),
                worker, "attempt-" + job.Key, 1, 1, Deadline, Deadline));
        }

        public Task<WorkerEntryResult> TryEnterAsync(WorkerJobGrant grant, WorkerCallbackBinding expected, string? expectedPayload,
            CancellationToken token)
        {
            var job = grant.Job;
            if (expectedPayload != job.Key || !_entered.TryAdd(job, grant)) throw Unexpected();
            return Task.FromResult(new WorkerEntryResult(new(Binding, InstanceRef.In(job.Partition, job.Actor),
                new JobTicket(Model, job.Key, null, Deadline), FailedAttempts: 0)));
        }

        public async Task<WorkerJobGrant?> TryRenewWorkerGrantAsync(WorkerJobGrant grant, TimeSpan lease, CancellationToken token)
        {
            if (grant.Job.Key == "b")
            {
                RenewalHeld.TrySetResult();
                await ReleaseRenewal.Task.WaitAsync(token);
            }
            return grant;
        }

        public Task<StageWorkerCompletion> StageWorkerCompletionAsync(WorkerJobGrant grant, JobFinished outcome, CancellationToken token)
        {
            if (outcome.Key != grant.Job.Key || _entered.GetValueOrDefault(grant.Job) != grant || !_staged.TryAdd(grant.Job, grant))
                throw Unexpected();
            if (outcome.Key == "elsewhere") StagedElsewhere.TrySetResult();
            return Task.FromResult(StageWorkerCompletion.Staged);
        }

        public Task<StagedWorkerCompletionPage> ReadStagedWorkerCompletionsAsync(string tenant, int partition,
            WorkerJobIdentity? after, int limit, CancellationToken token) => Task.FromResult(new StagedWorkerCompletionPage(
                _staged.Values.Where(grant => grant.Job.Partition == partition).ToArray(), null));

        internal Task<WorkerResultDisposition> AcceptAsync(WorkerJobGrant grant, TimeSpan retention, CancellationToken token)
        {
            if (!_staged.TryRemove(new KeyValuePair<WorkerJobIdentity, WorkerJobGrant>(grant.Job, grant))) throw Unexpected();
            Applications.Enqueue(grant.Job.Key);
            if (grant.Job.Key == "b") AppliedB.TrySetResult();
            if (grant.Job.Key == "c") AppliedC.TrySetResult();
            if (grant.Job.Key == "sibling") AppliedSibling.TrySetResult();
            return Task.FromResult(WorkerResultDisposition.Accepted);
        }

        public Task<int> SweepWorkerReceiptsAsync(string tenant, int limit, CancellationToken token) => Task.FromResult(0);
        public Task<StartedJob?> ReadStartedWorkerJobAsync(JobStart start, string? stateForActorType, CancellationToken token)
        {
            StartedReads.Enqueue(start.Job.Key);
            if (start.Job.Key == "unreadable") throw new IOException("The database does not answer at the moment.");
            return Task.FromResult(start.Job.Key == "given-elsewhere" ? null : Started(start, Model));
        }

        /// <summary>The job as the store gives it to the host.</summary>
        internal StartedJob Started(JobStart start, string model)
        {
            var job = start.Job;
            var grant = new WorkerJobGrant(job, new(job.Tenant, job.Partition, job.Actor, job.Creation), start.Worker, start.Attempt, 1, 1, Deadline, Deadline);
            _entered[job] = grant;
            var entry = new WorkerEntry(Binding, InstanceRef.In(job.Partition, job.Actor), new JobTicket(Model, job.Key, null, Deadline), FailedAttempts: 0);
            return new(grant, (new(new(job, 1, 0), model, null, job.Key, Binding, Deadline, null), entry), Now: 10_000);
        }
        public Task<bool> TryReturnStartedWorkerJobAsync(JobStart start, CancellationToken token)
        {
            Returned.Enqueue(start.Job.Key);
            return Task.FromResult(true);
        }
        public ValueTask<long> ReadWorkerTimeAsync(CancellationToken token) => ValueTask.FromResult(10_000L);
        public Task<WorkerCallbackBinding?> ReadWorkerBindingAsync(WorkerJobGrant grant, CancellationToken token,
            WorkerCallbackBinding? deniedBinding = null, string? expectedPayload = null) => throw Unexpected();
        public Task<ExpiredWorkerGrantPage> ReadExpiredWorkerGrantsAsync(string tenant, int partition,
            ActiveWorkerCursor? after, int limit, CancellationToken token) => Task.FromResult(new ExpiredWorkerGrantPage([], null));
        public Task<bool> TryExpireWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) => throw Unexpected();
        public Task<bool> TryReleaseWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) => throw Unexpected();
        public Task<QueuedWorkerDispatch?> ReadOfferedWorkerDispatchAsync(OfferedWorkerJob offer, string? stateForActorType, CancellationToken token) =>
            Task.FromResult<QueuedWorkerDispatch?>(new(new(offer.Job, 0, 0), Model, null, offer.Job.Key, Binding, Deadline, stateForActorType == Model ? "at pickup" : null));
        public Task<WorkerJobGrant?> TryTakeOfferedWorkerJobAsync(OfferedWorkerJob offer, string worker, TimeSpan lease, CancellationToken token) => Grant(offer.Job, worker);
        public Task<bool> TryReturnOfferedWorkerJobAsync(OfferedWorkerJob offer, CancellationToken token) => throw Unexpected();
        public Task<RetryWorkerJob> TryRetryWorkerJobAsync(WorkerJobGrant grant, TimeSpan delay, CancellationToken token) => throw Unexpected();

        private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
