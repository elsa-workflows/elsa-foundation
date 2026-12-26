using System.Collections.Concurrent;
using System.Collections.Immutable;
using ContractActor = Kernel.Foundation.Contracts.IActorType;
using ContractActorRef = Kernel.Foundation.Contracts.ActorRef;

namespace Kernel.Durable;

/// <summary>
/// Runs the background jobs of one host. The host's owners share it: the first one that starts runs the jobs of every
/// partition, whichever host owns it, and each owner applies the results of the partitions it owns.
/// </summary>
/// <param name="pools">The worker pools that the host is in, or null for the default pool alone.</param>
internal sealed class JobWorkers(IReadOnlyList<string> tenants, string? scheduleType,
    Func<QueuedWorkerDispatch, CancellationToken, ValueTask<JobHandler?>> find, int jobsPerHost, int jobsPerWorkflow,
    TimeSpan? workerLease = null, Action<JobQueueState>? queueChanged = null, Func<JobOffer, CancellationToken, ValueTask>? offer = null,
    IReadOnlyList<string>? pools = null, IReadOnlyList<string>? otherPools = null)
{
    /// <summary>Decides whether a schedule still owns a job, against the store.</summary>
    internal delegate ValueTask<bool> MatchesSchedule(WorkerJobIdentity job, ContractActorRef actor, JobSchedule schedule, CancellationToken token);

    internal static JobWorkers Create(JobWorkerSettings settings, string scheduleType, MatchesSchedule matchesSchedule)
    {
        if (settings.Tenants.Count == 0) throw new ArgumentException("A host runs the jobs of at least one tenant.", nameof(settings));
        return new(settings.Tenants.Select(scope => scope.Tenant).ToArray(), scheduleType, FindAsync,
            settings.JobsPerHost, settings.JobsPerWorkflow, queueChanged: settings.QueueChanged, offer: settings.Offer,
            pools: settings.Pools, otherPools: settings.OtherPools)
            { CarriesWorkForItsStarter = settings.Handlers.CarriesWorkForItsStarter };

        async ValueTask<JobHandler?> FindAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
        {
            var (job, binding) = (dispatch.Queued.Job, dispatch.Binding);
            // The store found the actor that this work was detached from only when another actor started this one.
            if ((dispatch.DetachedOrigin is not null) != settings.Handlers.CarriesWorkForItsStarter(dispatch.Model, binding.TypeData)) return null;
            var waiting = new WaitingJob(job.Tenant, dispatch.Model, new(binding.Reference), job.Key, binding.TypeData, dispatch.Arguments, dispatch.Deadline, dispatch.ScheduleState);
            if (await settings.Handlers.FindAsync(waiting, token) is not { } handler) return null;
            if (dispatch.Model != scheduleType) return handler;
            return handler.Schedule is { } schedule && await matchesSchedule(job, waiting.Actor, schedule, token) ? handler : null;
        }
    }

    /// <summary>The tenants whose jobs this host runs.</summary>
    internal IReadOnlyList<string> Tenants => tenants;
    internal Func<string, string, bool> CarriesWorkForItsStarter { get; init; } = (_, _) => false;
    /// <summary>Where the search for jobs starts. Hosts start at random partitions, so that they do not all compete for the same jobs.</summary>
    internal int? FirstPartition { get; init; }

    internal const int ScopeBatchSize = 64;
    private const int PageSize = 24;
    private const int AcceptConcurrency = 8;
    private const string LocalWorkerPrefix = "local-";
    private const string CarrierWorkerPrefix = "local-carrier-";
    private static readonly TimeSpan ReceiptRetention = TimeSpan.FromMinutes(2);

    // The pickup of every queue competes for the same slots of the host.
    private readonly JobQueue[] _queues = [.. tenants.SelectMany(tenant => (pools ?? [JobPool.Default]).Select(pool => new JobQueue(tenant, pool)))];
    private readonly int _jobsPerHost = Positive(jobsPerHost, nameof(jobsPerHost));
    private readonly int _jobsPerWorkflow = Positive(jobsPerWorkflow, nameof(jobsPerWorkflow));
    private readonly SemaphoreSlim _slots = new(jobsPerHost, jobsPerHost);
    // With another scheduler, the pickup has slots of its own. A scheduler that is full takes no job until a running one ends, and
    // the running ones need the slots above.
    private readonly SemaphoreSlim? _offerSlots = offer is null ? null : new(jobsPerHost, jobsPerHost);
    private SemaphoreSlim PickupSlots => _offerSlots ?? _slots;
    private readonly string _worker = $"{LocalWorkerPrefix}{Guid.NewGuid():N}";
    private readonly string _carrierWorker = $"{CarrierWorkerPrefix}{Guid.NewGuid():N}";
    // A one-minute job must leave time for another worker to take over after early loss.
    // Healthy attempts renew independently and remain bounded by the original deadline.
    private readonly TimeSpan _workerLease = ValidateLease(workerLease ?? TimeSpan.FromSeconds(15));

    // How long an offered job may wait in the other scheduler before it is offered again.
    private static readonly TimeSpan OfferLease = TimeSpan.FromMinutes(5);
    // How long the other scheduler gets to accept a job.
    private static readonly TimeSpan OfferTimeout = TimeSpan.FromSeconds(30);
    // How long this host keeps a job that the other scheduler refused, together with the slot that it took here.
    private static readonly TimeSpan RefusedOfferPause = TimeSpan.FromSeconds(5);

    // The owner that runs the jobs of this host, while one does.
    private sealed record Host(IWorkerJobStore Store, ActorAdapter Adapter, Action<Exception> ReportError, CancellationToken Stop);
    private Host? _host;

    // A closing host starts no more jobs. Later it abandons the ones that still run.
    private readonly CancellationTokenSource _closing = new();
    private readonly CancellationTokenSource _abandoned = new();
    private readonly SemaphoreSlim _pickup = new(1, 1);
    private ImmutableArray<PendingScopes> _results = [];
    private PendingScopes[] _waiting = [];
    private readonly ConcurrentDictionary<WorkerJobGrant, SweepWake> _running = new();
    private readonly JobQueueWatch _watch = new(tenants, pools ?? [JobPool.Default], otherPools ?? [], jobsPerHost, jobsPerWorkflow,
        queueChanged ?? (_ => { }), TimeProvider.System);

    private string WorkerFor(QueuedWorkerDispatch dispatch) => dispatch.DetachedOrigin is null ? _worker : _carrierWorker;

    private static int Positive(int value, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, name);
        return value;
    }

    private static TimeSpan ValidateLease(TimeSpan lease)
    {
        if (lease < TimeSpan.FromMilliseconds(3) || lease > TimeSpan.FromMilliseconds(int.MaxValue))
            throw new ArgumentOutOfRangeException(nameof(lease));
        return lease;
    }

    /// <summary>
    /// Applies the results of one owner's partitions until <paramref name="stop"/>. One owner of the host at a time also runs
    /// the jobs, and another one takes over when it stops.
    /// </summary>
    internal async Task RunAsync(IWorkerJobStore store, ActorAdapter adapter, AcceptStagedResult acceptStaged, int partitions,
        Func<int, bool> owns, Func<bool> stopping, Action<Exception> reportError, TimeSpan poll, CancellationToken stop)
    {
        Action<int> signalWaiting = SignalWaiting;
        Action<string> signalRunning = SignalRunning;
        if (Interlocked.CompareExchange(ref adapter.WakeQueued, signalWaiting, null) != null)
            throw new InvalidOperationException("The adapter already has job workers.");
        Volatile.Write(ref adapter.WakeRunning, signalRunning);
        var results = CreatePending(tenants.Count);
        ImmutableInterlocked.Update(ref _results, current => current.AddRange(results));
        try
        {
            await Task.WhenAll([RunJobsAsync(), .. tenants.Select((tenant, index) =>
                RunAcceptanceAsync(store, acceptStaged, tenant, partitions, owns, stopping, reportError, results[index], stop))]);
        }
        finally
        {
            Volatile.Write(ref adapter.WakeRunning, null);
            Interlocked.CompareExchange(ref adapter.WakeQueued, null, signalWaiting);
            ImmutableInterlocked.Update(ref _results, current => current.RemoveRange(results));
            foreach (var scopes in results) scopes.Dispose();
        }

        async Task RunJobsAsync()
        {
            try { await _pickup.WaitAsync(stop); }
            catch (OperationCanceledException) { return; }
            var waiting = CreatePending(_queues.Length);
            Volatile.Write(ref _waiting, waiting);
            var host = new Host(store, adapter, reportError, stop);
            Volatile.Write(ref _host, host);
            try
            {
                await Task.WhenAll([_watch.RunAsync(store, reportError, poll, stop),
                    .. _queues.Select((queue, index) => RunPickupAsync(host, queue, partitions, stopping, waiting[index])),
                    .. tenants.Select(tenant => RunExpiryAsync(store, tenant, partitions, stopping, reportError, poll, stop))]);
            }
            finally
            {
                Volatile.Write(ref _host, null);
                Volatile.Write(ref _waiting, []);
                foreach (var scopes in waiting) scopes.Dispose();
                _pickup.Release();
            }
        }

        PendingScopes[] CreatePending(int count) => [.. Enumerable.Range(0, count).Select(_ => new PendingScopes(partitions, poll))];
    }

    /// <summary>
    /// Runs a job that some host offered to another scheduler, unless the offer was used before or ended. Returns when this attempt
    /// is over, whatever its result. Fails without using the offer when this host cannot run the job.
    /// </summary>
    /// <param name="abandon">Gives the job back, so that it is offered again.</param>
    internal async Task RunOfferedAsync(string reference, CancellationToken abandon)
    {
        var offered = OfferedWorkerJob.Read(reference);
        if (!tenants.Contains(offered.Job.Tenant)) throw new InvalidOperationException("The background job belongs to another tenant.");
        using var starting = CancellationTokenSource.CreateLinkedTokenSource(abandon, _closing.Token);
        await _slots.WaitAsync(starting.Token);
        try
        {
            var host = Volatile.Read(ref _host) ?? throw new InvalidOperationException("This host does not run background jobs at the moment.");
            if (await host.Store.ReadOfferedWorkerDispatchAsync(offered, scheduleType, starting.Token) is not { } dispatch)
            {
                // A suspended workflow starts no jobs. Its job is offered again when the workflow goes on.
                await host.Store.TryReturnOfferedWorkerJobAsync(offered, starting.Token);
                return;
            }
            if (!_queues.Contains(new(offered.Job.Tenant, dispatch.Pool)))
                throw new InvalidOperationException($"This host is not in the worker pool '{dispatch.Pool}' of the background job '{offered.Job.Key}'.");
            var handler = await FindAsync(dispatch, starting.Token)
                ?? throw new InvalidOperationException($"This host does not have the code of the background job '{offered.Job.Key}'.");
            if (await host.Store.TryTakeOfferedWorkerJobAsync(offered, WorkerFor(dispatch), _workerLease, starting.Token) is not { } grant) return;
            using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(abandon, _abandoned.Token);
            await ExecuteAsync(host, dispatch, grant, handler.Actor, abandoned.Token);
        }
        finally { _slots.Release(); }
    }

    // The lookup may block or ignore its cancellation. It owns no grant, so a stopping host does not wait for it.
    private async Task<JobHandler?> FindAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
    {
        using var lookup = new HandlerCancellation(token);
        var handler = await Task.Run(() => find(dispatch, lookup.Token).AsTask(), token).WaitAsync(token);
        return handler?.Actor.Type == dispatch.Model ? handler : null;
    }

    /// <summary>
    /// Stops taking jobs and lets the running ones finish for at most <paramref name="grace"/>. The rest is cancelled and given
    /// back, so that another host can run it at once. Call it while the owners still run, so that they can apply the results.
    /// </summary>
    internal async Task DrainAsync(TimeSpan grace, CancellationToken token)
    {
        await _closing.CancelAsync();
        // A job holds its slot, and no job starts without one.
        SemaphoreSlim[] slots = _offerSlots is null ? [_slots] : [_offerSlots, _slots];
        var held = 0;
        if (await TakeSlotsAsync(grace)) return;
        await _abandoned.CancelAsync();
        await TakeSlotsAsync(AbandonGrace);

        async Task<bool> TakeSlotsAsync(TimeSpan limit)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(limit);
            try
            {
                for (; held < slots.Length * _jobsPerHost; held++) await slots[held / _jobsPerHost].WaitAsync(wait.Token);
                return true;
            }
            catch (OperationCanceledException) { return false; }
        }
    }

    // How long a stop waits for cancelled jobs to return and be given back.
    private static readonly TimeSpan AbandonGrace = TimeSpan.FromSeconds(1);

    private void SignalWaiting(int scope)
    {
        foreach (var scopes in Volatile.Read(ref _waiting)) scopes.Signal(scope);
    }

    // A commit of an owner here may have ended these jobs. Jobs of an owner elsewhere learn it from their next renewal.
    private void SignalRunning(string actor)
    {
        foreach (var (grant, wake) in _running)
            if (grant.Job.Actor == actor) wake.Signal();
    }

    private void SignalResults(int scope)
    {
        foreach (var scopes in _results) scopes.Signal(scope);
    }

    private async Task RunPickupAsync(Host host, JobQueue queue, int partitions, Func<bool> ownerStopping, PendingScopes ready)
    {
        var (store, _, reportError, stop) = host;
        var after = new WorkerJobIdentity?[partitions];
        var starting = new ConcurrentDictionary<WorkerJobIdentity, byte>();
        var jobs = new List<Task>();
        var first = FirstPartition ?? Random.Shared.Next(partitions);
        var hints = partitions > 1
            ? new ScopeHints(store, queue.Tenant, partitions, WorkerScan.Queued(queue.Pool), null, reportError) : null;
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(stop, _closing.Token);
        try
        {
            for (var reason = SweepReason.Tick; reason != SweepReason.Stopped && !ownerStopping(); reason = await WaitForSweepAsync())
            {
                if (reason == SweepReason.Tick || partitions == 1) await SweepAsync();
                else
                    for (var count = 0; count < ScopeBatchSize && !ownerStopping() && ready.TryTake(out var scope); count++)
                        await StartJobsAsync(scope, after: null);
                ready.SignalRemaining();
            }
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        finally
        {
            await closing.CancelAsync();
            await Task.WhenAll(jobs);
        }

        async Task SweepAsync()
        {
            hints?.Reset();
            for (var index = 0; index < partitions && !ownerStopping(); index++)
            {
                var scope = (first + index) % partitions;
                after[scope] = hints is null || await hints.MayHaveWorkAsync(scope, closing.Token)
                    ? await StartJobsAsync(scope, after[scope]) : null;
            }
        }

        // Every job takes its slot before the host reads more about it. A page may wait here for slots and be out of date
        // by then: each start checks its job again.
        async Task<WorkerJobIdentity?> StartJobsAsync(int scope, WorkerJobIdentity? after)
        {
            try
            {
                var page = await store.ReadQueuedWorkerJobsAsync(queue, scope, after, PageSize, closing.Token);
                foreach (var queued in page.Jobs)
                {
                    if (queued.OccupiedSlots >= _jobsPerWorkflow || starting.ContainsKey(queued.Job)) continue;
                    await PickupSlots.WaitAsync(closing.Token);
                    jobs.RemoveAll(job => job.IsCompleted);
                    starting.TryAdd(queued.Job, 0);
                    jobs.Add(Task.Run(() => RunJobAsync(queued)));
                }
                return page.Next;
            }
            catch (Exception error) when (!closing.IsCancellationRequested)
            {
                reportError(error);
                return after;
            }
        }

        async Task RunJobAsync(QueuedWorkerJob queued)
        {
            // The slot that a job needs to run here, when the pickup's slot is not that one.
            SemaphoreSlim? running = null;
            try
            {
                if (await store.ReadQueuedWorkerDispatchAsync(queued, scheduleType, closing.Token) is not { } dispatch ||
                    await FindAsync(dispatch, closing.Token) is not { } handler) return;
                var offers = offer is not null && handler.Name is not null;
                if (_offerSlots is not null && !offers)
                {
                    await _slots.WaitAsync(closing.Token);
                    running = _slots;
                }
                // Only the locked grant decides. Another host may have the job by now, or its workflow may run enough jobs.
                if (await store.TryGrantDispatchedWorkerJobAsync(dispatch, WorkerFor(dispatch), _jobsPerWorkflow,
                    offers ? OfferLease : _workerLease, closing.Token) is not { } grant) return;
                starting.TryRemove(queued.Job, out _);
                if (offers) await OfferAsync(grant, handler.Name!, dispatch.Pool);
                else await ExecuteAsync(host, dispatch, grant, handler.Actor, _abandoned.Token);
            }
            catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
            catch (Exception error) { reportError(error); }
            finally
            {
                starting.TryRemove(queued.Job, out _);
                running?.Release();
                PickupSlots.Release();
            }
        }

        // The other scheduler starts the job when it wants to, on any host. An offer that it loses ends with its lease.
        async Task OfferAsync(WorkerJobGrant grant, string name, string pool)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            limit.CancelAfter(OfferTimeout);
            using var offering = new HandlerCancellation(limit.Token);
            var offered = new JobOffer(new OfferedWorkerJob(grant.Job, grant.Attempt).ToReference(), name, pool);
            // The scheduler may block or ignore its cancellation, and a stopping host does not wait for it.
            try { await Task.Run(() => offer!(offered, offering.Token).AsTask(), limit.Token).WaitAsync(limit.Token); }
            catch (Exception error)
            {
                if (!closing.IsCancellationRequested) reportError(error);
                try { await Task.Delay(RefusedOfferPause, closing.Token); }
                catch (OperationCanceledException) { }
                await store.TryReleaseWorkerGrantAsync(grant, stop);
            }
        }

        async Task<SweepReason> WaitForSweepAsync()
        {
            if (PickupSlots.CurrentCount > 0 && !ready.HasPending) _watch.Idle(queue);
            try { return await ready.WaitAsync(closing.Token); }
            finally { _watch.Busy(queue); }
        }
    }

    /// <summary>
    /// Passes the cancellation of the host on to a handler. What the handler does when it is cancelled can block or fail, and
    /// nothing waits for it. A handler that outlives its host is still told: the source is never disposed.
    /// </summary>
    private sealed class HandlerCancellation : IDisposable
    {
        private readonly CancellationTokenSource _source = new();
        private readonly CancellationToken[] _tokens;
        private readonly CancellationTokenRegistration[] _registrations;

        internal HandlerCancellation(params CancellationToken[] tokens)
        {
            _tokens = tokens;
            _registrations = [.. tokens.Select(token => token.UnsafeRegister(static state => ((HandlerCancellation)state!).Cancel(), this))];
        }

        internal CancellationToken Token => _source.Token;

        private async void Cancel()
        {
            try { await _source.CancelAsync(); }
            catch (AggregateException) { }
        }

        public void Dispose()
        {
            foreach (var registration in _registrations) registration.Dispose();
            // A disposed registration drops the callback that it has not run yet.
            if (_tokens.Any(token => token.IsCancellationRequested)) Cancel();
        }
    }

    private async Task RunAcceptanceAsync(IWorkerJobStore store, AcceptStagedResult acceptStaged, string tenant, int partitions,
        Func<int, bool> owns, Func<bool> stopping, Action<Exception> reportError, PendingScopes ready, CancellationToken stop)
    {
        var after = new WorkerJobIdentity?[partitions];
        var hints = partitions > 1
            ? new ScopeHints(store, tenant, partitions, WorkerScan.Staged, owns, reportError) : null;
        try
        {
            for (var reason = SweepReason.Tick; reason != SweepReason.Stopped && !stopping(); reason = await ready.WaitAsync(stop))
            {
                // Results that wait together share one pass of the owner.
                var fullSweep = reason == SweepReason.Tick || partitions == 1;
                await Parallel.ForEachAsync(fullSweep ? SweepAsync() : SignalledAsync(),
                    new ParallelOptions { MaxDegreeOfParallelism = AcceptConcurrency, CancellationToken = stop },
                    async (scope, _) => await AcceptAsync(scope, fullSweep));
                ready.SignalRemaining();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

        async IAsyncEnumerable<int> SweepAsync()
        {
            hints?.Reset();
            for (var scope = 0; scope < partitions && !stopping(); scope++)
                if (owns(scope) && (hints is null || await hints.MayHaveWorkAsync(scope, stop))) yield return scope;
                else after[scope] = null;
        }

        async IAsyncEnumerable<int> SignalledAsync()
        {
            await Task.CompletedTask;
            for (var count = 0; count < ScopeBatchSize && !stopping() && ready.TryTake(out var scope); count++)
                if (owns(scope)) yield return scope;
        }

        async Task AcceptAsync(int scope, bool fullSweep)
        {
            try
            {
                // A new staged row may sort before the periodic cursor. A hint can
                // read one leading page without moving the periodic sweep's position.
                var page = await store.ReadStagedWorkerCompletionsAsync(tenant, scope, fullSweep ? after[scope] : null, PageSize, stop);
                foreach (var grant in page.Grants)
                {
                    if (!owns(scope) || stopping()) break;
                    // Accepted and AlreadyAccepted require no second application. A refusal leaves
                    // any eligible staged row discoverable on a later pass or by the successor.
                    if (await acceptStaged(grant, ReceiptRetention, stop) == WorkerResultDisposition.Accepted)
                        SignalWaiting(grant.Job.Partition);
                }
                if (fullSweep) after[scope] = page.Next;
            }
            catch (Exception error) when (!stop.IsCancellationRequested) { reportError(error); }
        }
    }

    private async Task RunExpiryAsync(IWorkerJobStore store, string tenant, int partitions, Func<bool> stopping,
        Action<Exception> reportError, TimeSpan poll, CancellationToken stop)
    {
        var after = new ActiveWorkerCursor?[partitions];
        using var timer = new PeriodicTimer(poll);
        Task cleanup = Task.CompletedTask;
        var hints = partitions > 1
            ? new ScopeHints(store, tenant, partitions, WorkerScan.Assigned, null, reportError) : null;
        try
        {
            do
            {
                hints?.Reset();
                for (var scope = 0; scope < partitions && !stopping(); scope++)
                {
                    try
                    {
                        if (hints is not null && !await hints.MayHaveWorkAsync(scope, stop))
                        {
                            after[scope] = null;
                            continue;
                        }
                        var page = await store.ReadExpiredWorkerGrantsAsync(tenant, scope, after[scope], PageSize, stop);
                        foreach (var grant in page.Grants)
                        {
                            var self = grant.Job.Partition == grant.Origin.Partition && grant.Job.Actor == grant.Origin.Actor &&
                                grant.Job.Creation == grant.Origin.Creation;
                            var prefix = self ? LocalWorkerPrefix : CarrierWorkerPrefix;
                            if ((self || grant.Job.Actor != grant.Origin.Actor) &&
                                grant.Worker.StartsWith(prefix, StringComparison.Ordinal) &&
                                Guid.TryParseExact(grant.Worker.AsSpan(prefix.Length), "N", out _))
                                await store.TryExpireWorkerGrantAsync(grant, stop);
                        }
                        after[scope] = page.Next;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                    catch (Exception error) { reportError(error); }
                }
                // A slow maintenance call must not postpone the next worker expiry scan.
                if (cleanup.IsCompleted && !stopping())
                {
                    await cleanup;
                    cleanup = Task.Run(CleanupAsync);
                }
            }
            while (!stopping() && await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { await cleanup; }

        async Task CleanupAsync()
        {
            try
            {
                for (var page = 0; page < 3 && !stopping(); page++)
                {
                    if (await store.SweepWorkerReceiptsAsync(tenant, 64, stop) < 64 || page == 2) break;
                    await Task.Delay(TimeSpan.FromMilliseconds(20), stop);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception error) { reportError(error); }
        }
    }

    private async Task ExecuteAsync(Host host, QueuedWorkerDispatch dispatch, WorkerJobGrant grant, ContractActor handler, CancellationToken abandon)
    {
        var (store, adapter, reportError, stop) = host;
        // The lease ends the attempt unless a renewal moves it. A refused renewal ends the wait for the handler, not the save
        // of its result. Giving the job back only cancels its handler.
        using var lease = CancellationTokenSource.CreateLinkedTokenSource(stop);
        // The handler has a timer of its own: cancelling a store call blocks while PostgreSQL is silent, and may not hold up the handler's end.
        using var granted = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var work = new HandlerCancellation(granted.Token, abandon);
        try
        {
            var now = await store.ReadWorkerTimeAsync(lease.Token);
            if (grant.LeaseUntil <= now) return;
            EndAttemptAt(grant.LeaseUntil, now);

            // A synchronous handler can run before the entry call returns its task.
            var callback = Task.Run(() => store.TryExecuteQualifiedWorkerJobAsync(
                grant, WorkerFor(dispatch), adapter, work.Token, dispatch.TicketPayload, dispatch.Binding, handler), work.Token);
            var attempt = FinishAsync(callback);
            await Task.WhenAll(attempt, RenewAsync(attempt));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { reportError(error); }

        void EndAttemptAt(long leaseUntil, long now)
        {
            var left = TimeSpan.FromMilliseconds(Math.Max(0, leaseUntil - now));
            granted.CancelAfter(left);
            lease.CancelAfter(left);
        }

        async Task FinishAsync(Task<JobOutcome?> callback)
        {
            JobOutcome? outcome;
            // A handler that ignores its cancellation holds neither a slot nor a stopping host.
            try { outcome = await callback.WaitAsync(granted.Token); }
            catch (OperationCanceledException) when (abandon.IsCancellationRequested && !granted.IsCancellationRequested)
            {
                await store.TryReleaseWorkerGrantAsync(grant, lease.Token);
                return;
            }
            if (outcome is null) return;
            // The job has run, so a failed save is tried again for as long as the lease holds.
            for (var delay = TimeSpan.FromMilliseconds(50);; delay = TimeSpan.FromMilliseconds(Math.Min(1_000, delay.TotalMilliseconds * 2)))
            {
                try
                {
                    // Both check the current attempt in the store. The first save may have been committed without an answer.
                    if (outcome.RetryAfter is { } wait && await store.TryRetryWorkerJobAsync(grant, wait, lease.Token) is var retry and not RetryWorkerJob.TooLate)
                    {
                        // The next job of the workflow can have the slot.
                        if (retry == RetryWorkerJob.Retried) SignalWaiting(grant.Job.Partition);
                        return;
                    }
                    if (await store.StageWorkerCompletionAsync(grant, outcome.Finished, lease.Token) is StageWorkerCompletion.Staged or StageWorkerCompletion.AlreadyStaged)
                        SignalResults(grant.Job.Partition);
                    return;
                }
                catch (Exception error) when (!lease.IsCancellationRequested) { reportError(error); }
                await Task.Delay(delay, lease.Token);
            }
        }

        async Task RenewAsync(Task attempt)
        {
            var current = grant;
            using var wake = new SweepWake(_workerLease / 3);
            _running[grant] = wake;
            try
            {
                while (await Task.WhenAny(attempt, wake.WaitAsync(CancellationToken.None)) != attempt && !lease.IsCancellationRequested)
                {
                    try
                    {
                        if (await store.TryRenewWorkerGrantAsync(current, _workerLease, lease.Token) is not { } renewed)
                        {
                            // The job was cancelled or timed out, or another attempt has it.
                            await granted.CancelAsync();
                            return;
                        }
                        if (renewed.LeaseUntil <= current.LeaseUntil) continue;
                        current = renewed;
                        var sampled = await store.ReadWorkerTimeAsync(lease.Token);
                        EndAttemptAt(current.LeaseUntil, sampled);
                    }
                    catch (OperationCanceledException) when (lease.IsCancellationRequested) { return; }
                    catch (Exception error) { reportError(error); }
                }
            }
            finally { _running.TryRemove(grant, out _); }
        }
    }
}
