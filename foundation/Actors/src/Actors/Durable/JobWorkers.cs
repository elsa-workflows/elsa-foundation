using System.Collections.Concurrent;
using System.Collections.Immutable;
using Elsa.Actors.Metrics;
using ContractActor = Elsa.Actors.Core.IActorType;

namespace Elsa.Actors.Durable;

/// <summary>
/// Runs the background jobs of one host. The host's owners share it: the first one that starts runs the jobs of every
/// partition, whichever host owns it, and each owner applies the results of the partitions it owns.
/// </summary>
/// <param name="pools">The worker pools that the host is in, or null for the default pool alone.</param>
internal sealed partial class JobWorkers(IReadOnlyList<string> tenants, string? stateForActorType,
    Func<QueuedWorkerDispatch, CancellationToken, ValueTask<JobRoute?>> find, int jobsPerHost, int jobsPerWorkflow,
    TimeSpan? workerLease = null, Action<JobQueueState>? queueChanged = null, Func<JobOffer, CancellationToken, ValueTask>? offer = null,
    IReadOnlyList<string>? pools = null, IReadOnlyList<string>? otherPools = null, CancellationToken hostStopping = default)
{
    /// <summary>The tenants whose jobs this host runs.</summary>
    internal IReadOnlyList<string> Tenants => tenants;
    internal Func<string, string, bool> CarriesWorkForItsStarter { get; init; } = (_, _) => false;
    /// <summary>The pools for the jobs that name none, by the number of the partition group that their actor is in.</summary>
    internal IReadOnlyDictionary<int, string>? PoolsByGroup { get; init; }
    /// <summary>Where the search for jobs starts. Hosts start at random partitions, so that they do not all compete for the same jobs.</summary>
    internal int? FirstPartition { get; init; }

    internal const int ScopeBatchSize = 64;
    private const int PageSize = 24;
    private const int AcceptConcurrency = 8;
    private const string LocalWorkerPrefix = "local-";
    private const string CarrierWorkerPrefix = "local-carrier-";
    private static readonly TimeSpan ReceiptRetention = TimeSpan.FromMinutes(2);

    // The pickup of every queue competes for the same slots of the host.
    private readonly JobQueue[] _queues = [.. Queues(tenants, pools)];
    // A commit can take seconds, and the slots that it keeps for its own jobs do nothing in that time. So the commits with jobs for one queue
    // together keep no more than its equal part of the slots, which leaves room for the other queues.
    private readonly Dictionary<JobQueue, SemaphoreSlim> _reservations = CreateReservations([.. Queues(tenants, pools)], jobsPerHost);
    private readonly int _jobsPerHost = Positive(jobsPerHost, nameof(jobsPerHost));
    private readonly int _jobsPerWorkflow = Positive(jobsPerWorkflow, nameof(jobsPerWorkflow));
    private readonly SemaphoreSlim _slots = new(jobsPerHost, jobsPerHost);
    // With another scheduler, the pickup has slots of its own. A scheduler that is full takes no job until a running one ends, and
    // the running ones need the slots above.
    private readonly SemaphoreSlim? _offerSlots = offer is null ? null : new(jobsPerHost, jobsPerHost);
    private SemaphoreSlim PickupSlots => _offerSlots ?? _slots;
    private readonly string _worker = $"{LocalWorkerPrefix}{Guid.NewGuid():N}";
    private readonly string _carrierWorker = $"{CarrierWorkerPrefix}{Guid.NewGuid():N}";
    // A lost job soon goes to another worker. A healthy attempt renews its lease for as long as it runs.
    private readonly TimeSpan _workerLease = ValidateLease(workerLease ?? TimeSpan.FromSeconds(15));

    // How long a result may be in memory only. When this host dies in that time, the job runs again.
    private static readonly TimeSpan HandInPatience = TimeSpan.FromMilliseconds(250);

    // How long an offered job may wait in the other scheduler before it is offered again.
    private static readonly TimeSpan OfferLease = TimeSpan.FromMinutes(5);
    // How long the other scheduler gets to accept a job.
    private static readonly TimeSpan OfferTimeout = TimeSpan.FromSeconds(30);
    // How long this host keeps a job that the other scheduler refused, together with the slot that it took here.
    private static readonly TimeSpan RefusedOfferPause = TimeSpan.FromSeconds(5);

    // The owner that runs the jobs of this host, while one does.
    private sealed record Host(IWorkerJobStore Store, ActorAdapter Adapter, Action<Exception> ReportError, CancellationToken Stop)
    {
        internal RunningTasks Started { get; } = new();
    }
    private Host? _host;

    // The owners of this host that take a result without it being stored first.
    private sealed record LocalOwner(Func<int, bool> Owns, HandInResult HandIn);
    private ImmutableArray<LocalOwner> _owners = [];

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

    private static IEnumerable<JobQueue> Queues(IReadOnlyList<string> tenants, IReadOnlyList<string>? pools) =>
        tenants.SelectMany(tenant => (pools ?? [JobPool.Default]).Select(pool => new JobQueue(tenant, pool)));

    private static Dictionary<JobQueue, SemaphoreSlim> CreateReservations(JobQueue[] queues, int slots) =>
        queues.ToDictionary(queue => queue, _ => new SemaphoreSlim(Math.Max(1, slots / queues.Length)));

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
        Func<int, bool> owns, Func<bool> stopping, Action<Exception> reportError, TimeSpan poll, CancellationToken stop,
        HandInResult? handIn = null)
    {
        Action<int> signalWaiting = SignalWaiting;
        Action<string> signalRunning = SignalRunning;
        if (Interlocked.CompareExchange(ref adapter.WakeQueued, signalWaiting, null) != null)
            throw new InvalidOperationException("The adapter already has job workers.");
        Volatile.Write(ref adapter.JobEnded, SignalEnded);
        Volatile.Write(ref adapter.WakeRunning, signalRunning);
        Volatile.Write(ref adapter.JobStarter, OwnJobs);
        var results = CreatePending(tenants.Count);
        ImmutableInterlocked.Update(ref _results, current => current.AddRange(results));
        var owner = handIn is null ? null : new LocalOwner(owns, handIn);
        if (owner is not null) ImmutableInterlocked.Update(ref _owners, current => current.Add(owner));
        try
        {
            await Task.WhenAll([RunJobsAsync(), .. tenants.Select((tenant, index) =>
                RunAcceptanceAsync(store, acceptStaged, tenant, partitions, owns, stopping, reportError, results[index], stop))]);
        }
        finally
        {
            if (owner is not null) ImmutableInterlocked.Update(ref _owners, current => current.Remove(owner));
            Volatile.Write(ref adapter.JobStarter, null);
            Volatile.Write(ref adapter.WakeRunning, null);
            Volatile.Write(ref adapter.JobEnded, null);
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
                await host.Started.CloseAsync();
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
        using var starting = CancellationTokenSource.CreateLinkedTokenSource(abandon, _closing.Token, hostStopping);
        await _slots.WaitAsync(starting.Token);
        try
        {
            var host = Volatile.Read(ref _host) ?? throw new InvalidOperationException("This host does not run background jobs at the moment.");
            if (await host.Store.ReadOfferedWorkerDispatchAsync(offered, stateForActorType, starting.Token) is not { } dispatch)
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
    private async Task<JobRoute?> FindAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
    {
        using var lookup = new HandlerCancellation(token);
        var handler = await Task.Run(() => find(dispatch, lookup.Token).AsTask(), token).WaitAsync(token);
        return handler?.Actor.Type == dispatch.Model ? handler : null;
    }

    /// <summary>How many jobs run here now.</summary>
    internal int Running => _running.Count;

    /// <summary>
    /// Stops taking jobs and lets the running ones finish for at most <paramref name="grace"/>. The rest is cancelled and given
    /// back, so that another host can run it at once. Call it while the owners still run, so that they can apply the results.
    /// </summary>
    /// <returns>How many jobs were cancelled.</returns>
    internal async Task<int> DrainAsync(TimeSpan grace, CancellationToken token)
    {
        await _closing.CancelAsync();
        // A job holds its slot, and no job starts without one.
        SemaphoreSlim[] slots = _offerSlots is null ? [_slots] : [_offerSlots, _slots];
        var held = 0;
        if (await TakeSlotsAsync(grace)) return 0;
        var cancelled = Running;
        await _abandoned.CancelAsync();
        await TakeSlotsAsync(AbandonGrace);
        return cancelled;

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

    // The next job of the workflow can have the place of a job that ended.
    private void SignalEnded(int scope)
    {
        foreach (var scopes in Volatile.Read(ref _waiting)) scopes.SignalIfJobsWait(scope);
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
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(stop, _closing.Token, hostStopping);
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
            for (var index = 0; index < partitions && !ownerStopping() && hints is not { IsDatabaseAway: true }; index++)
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
                if (after is null) ready.Found(scope, page.Jobs.Length != 0 || page.Next is not null);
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
                hints?.PageFailed();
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
                if (await store.ReadQueuedWorkerDispatchAsync(queued, stateForActorType, closing.Token) is not { } dispatch) return;
                if (await FindAsync(dispatch, closing.Token) is not { } handler)
                {
                    EngineMetrics.SkippedJobs.Add();
                    return;
                }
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
        // Where the reading of each partition goes on.
        var after = new WorkerJobIdentity?[partitions];
        var unfinished = new ConcurrentQueue<int>();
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
                    async (item, _) => await AcceptAsync(item.Scope, item.Onward));
                ready.SignalRemaining();
                if (!unfinished.IsEmpty) ready.Wake();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

        async IAsyncEnumerable<(int Scope, bool Onward)> SweepAsync()
        {
            hints?.Reset();
            unfinished.Clear();
            for (var scope = 0; scope < partitions && !stopping() && hints is not { IsDatabaseAway: true }; scope++)
                if (owns(scope) && (hints is null || await hints.MayHaveWorkAsync(scope, stop))) yield return (scope, true);
                else after[scope] = null;
        }

        async IAsyncEnumerable<(int Scope, bool Onward)> SignalledAsync()
        {
            await Task.CompletedTask;
            for (var count = unfinished.Count; count > 0 && !stopping() && unfinished.TryDequeue(out var scope); count--)
                if (owns(scope)) yield return (scope, true);
            for (var count = 0; count < ScopeBatchSize && !stopping() && ready.TryTake(out var scope); count++)
                if (owns(scope)) yield return (scope, false);
        }

        async Task AcceptAsync(int scope, bool onward)
        {
            try
            {
                // A new staged row may sort before the cursor. A hint can
                // read one leading page without moving that cursor back.
                var page = await store.ReadStagedWorkerCompletionsAsync(tenant, scope, onward ? after[scope] : null, PageSize, stop);
                // The owner takes the results that wait for it in one pass, so they are offered together.
                var accepted = await Task.WhenAll(page.Grants.Select(AcceptGrantAsync));
                if (!onward && after[scope] is not null) return;
                after[scope] = page.Next;
                // The other partitions get their turn before the next page of this one. Results that their run can't take yet can fill
                // whole pages: those are read on at the pace of the periodic pass.
                if (page.Next is not null && accepted.Contains(true)) unfinished.Enqueue(scope);
            }
            catch (Exception error) when (!stop.IsCancellationRequested)
            {
                hints?.PageFailed();
                reportError(error);
            }
        }

        async Task<bool> AcceptGrantAsync(WorkerJobGrant grant)
        {
            if (!owns(grant.Job.Partition) || stopping()) return false;
            try
            {
                // Accepted and AlreadyAccepted require no second application. A refusal leaves
                // any eligible staged row discoverable on a later pass or by the successor.
                if (await acceptStaged(grant, ReceiptRetention, stop) != WorkerResultDisposition.Accepted) return false;
                SignalEnded(grant.Job.Partition);
                return true;
            }
            catch (Exception error) when (!stop.IsCancellationRequested)
            {
                reportError(error);
                return false;
            }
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
                for (var scope = 0; scope < partitions && !stopping() && hints is not { IsDatabaseAway: true }; scope++)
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
                    catch (Exception error)
                    {
                        hints?.PageFailed();
                        reportError(error);
                    }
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

    /// <summary>Offers a result to the owner in this host. False when it has to be stored, also while the owner still has it.</summary>
    private async Task<bool> HandInAsync(WorkerJobGrant grant, JobFinished outcome, CancellationToken abandon)
    {
        if (_owners.FirstOrDefault(owner => owner.Owns(grant.Job.Partition)) is not { } owner) return false;
        var taken = owner.HandIn(grant, outcome, ReceiptRetention);
        return await Task.WhenAny(taken, Task.Delay(HandInPatience, abandon)) == taken && await taken;
    }

    private async Task ExecuteAsync(Host host, QueuedWorkerDispatch dispatch, WorkerJobGrant grant, ContractActor handler, CancellationToken abandon,
        EnteredWork? entered = null)
    {
        using var measured = EngineMetrics.Jobs.Begin();
        var (store, adapter, reportError, stop) = host;
        // The lease ends the attempt unless a renewal moves it. A refused renewal ends the wait for the handler, not the save
        // of its result. Giving the job back only cancels its handler.
        using var lease = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var expiry = new CancellationTokenSource();
        using var granted = CancellationTokenSource.CreateLinkedTokenSource(stop, expiry.Token);
        using var expired = expiry.Token.UnsafeRegister(static lease => StoreCallCancellation.Start((CancellationTokenSource)lease!), lease);
        using var work = new HandlerCancellation(granted.Token, abandon);
        try
        {
            var now = entered?.Now ?? await store.ReadWorkerTimeAsync(lease.Token);
            if (grant.LeaseUntil <= now) return;
            expiry.CancelAfter(TimeSpan.FromMilliseconds(grant.LeaseUntil - now));

            // A synchronous handler can run before the entry call returns its task.
            var callback = Task.Run(() => entered is not null
                ? WorkerJobExecution.ExecuteEnteredWorkerJobAsync(grant, adapter, entered.Entry, entered.IsRunning.TryTake, work.Token, handler)
                : store.TryExecuteQualifiedWorkerJobAsync(
                    grant, WorkerFor(dispatch), adapter, work.Token, dispatch.TicketPayload, dispatch.Binding, handler), work.Token);
            var attempt = FinishAsync(callback);
            await Task.WhenAll(attempt, RenewAsync(attempt));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { reportError(error); }

        async Task FinishAsync(Task<JobOutcome?> callback)
        {
            JobOutcome? outcome;
            // A handler that ignores its cancellation holds neither a slot nor a stopping host.
            try { outcome = await callback.WaitAsync(granted.Token); }
            catch (OperationCanceledException) when (abandon.IsCancellationRequested && !granted.IsCancellationRequested)
            {
                if (entered is not { IsRunning.IsTaken: false }) await store.TryReleaseWorkerGrantAsync(grant, lease.Token);
                return;
            }
            if (outcome is null) return;
            if (outcome.RetryAfter is null)
            {
                // The code has returned, so that the end of the workflow has nothing to cancel here any more. The lease is still renewed.
                _running.TryRemove(grant, out _);
                if (await HandInAsync(grant, outcome.Finished, abandon)) return;
            }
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
                        expiry.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(0, current.LeaseUntil - sampled)));
                    }
                    catch (OperationCanceledException) when (lease.IsCancellationRequested) { return; }
                    catch (Exception error) { reportError(error); }
                }
            }
            finally { _running.TryRemove(grant, out _); }
        }
    }
}
