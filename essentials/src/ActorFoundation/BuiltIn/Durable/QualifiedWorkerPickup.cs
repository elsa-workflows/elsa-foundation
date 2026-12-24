using System.Threading.Channels;
using ContractActor = Kernel.Foundation.Contracts.IActorType;

namespace Kernel.Durable;

// The private host enrolls one tenant and its local default pool. Route selection may inspect the
// committed arguments and executable, but it does not enter the callback or hold a database lock.
internal sealed class QualifiedWorkerPickup(string tenant,
    Func<QueuedWorkerDispatch, CancellationToken, ValueTask<bool>> canExecute, TimeSpan? workerLease = null,
    int localConcurrency = 2, int originLimit = 2, string? unpinnedModel = null, string? attachedModel = null, string? hostModel = null)
{
    internal string Tenant => tenant;

    // A pickup store delegates timed jobs to its dispatcher. An ordinary owner would skip every ticket.
    internal static void RequireOwner(bool usesPickup, bool usesAssignments,
        QualifiedWorkerPickup? pickup, bool hasResultIntake)
    {
        if (usesPickup && (pickup is null || !hasResultIntake))
            throw new NotSupportedException("The selected store requires a worker dispatcher before ownership starts.");
        if (!usesPickup && pickup is not null)
            throw new NotSupportedException("Worker pickup requires the pickup qualification profile.");
        if (hasResultIntake && !usesAssignments)
            throw new NotSupportedException("Worker result submission requires the worker assignment qualification profile.");
    }

    // A shell may host several partition owners. They compete for the same execution slots.
    internal Func<QueuedWorkerDispatch, CancellationToken, ValueTask<ContractActor?>>? BindHost { get; init; }
    internal SemaphoreSlim? HostSlots { get; init; }
    internal TenantMaintenance? SharedMaintenance { get; init; }

    // One instance belongs to the opened store and its worker tenant. The live owner
    // running expiry can change. Its successor inherits the scan positions.
    internal sealed class TenantMaintenance
    {
        private readonly SemaphoreSlim _expiry = new(1, 1);
        private readonly SemaphoreSlim _receipts = new(1, 1);
        private ActiveWorkerCursor?[]? _after;

        internal async Task RunExpiryAsync(int partitions, Func<ActiveWorkerCursor?[], Task> run, CancellationToken stop)
        {
            await _expiry.WaitAsync(stop);
            try
            {
                stop.ThrowIfCancellationRequested();
                _after ??= new ActiveWorkerCursor?[partitions];
                if (_after.Length != partitions)
                    throw new InvalidOperationException("The worker maintenance partition count changed for the opened store.");
                await run(_after);
            }
            finally { _expiry.Release(); }
        }

        // Hold the receipt permit until polling and any in-flight cleanup finish.
        // Expiry can continue even if that cleanup ignores cancellation.
        internal async Task RunReceiptCleanupAsync(Func<Task> poll, CancellationToken stop)
        {
            await _receipts.WaitAsync(stop);
            try
            {
                stop.ThrowIfCancellationRequested();
                await poll();
            }
            finally { _receipts.Release(); }
        }
    }
    internal Func<string, string, bool>? SharesJobOrigin { get; init; }
    internal const int ScopeBatchSize = 64;
    private const int PageSize = 24;
    // Local execution capacity, route lookups and the per-origin grant limit are independent.
    private readonly int _localConcurrency = Positive(localConcurrency, nameof(localConcurrency));
    private const int RouteConcurrency = 2;
    private readonly int _originLimit = Positive(originLimit, nameof(originLimit));
    private const string LocalWorkerPrefix = "local-";
    private const string CarrierWorkerPrefix = "local-carrier-";
    private readonly string _carrierWorker = $"{CarrierWorkerPrefix}{Guid.NewGuid():N}";
    private string WorkerFor(QueuedWorkerDispatch dispatch) => dispatch.DetachedOrigin is null ? _worker : _carrierWorker;
    private static readonly TimeSpan ReceiptRetention = TimeSpan.FromMinutes(2);
    private readonly string _worker = $"{LocalWorkerPrefix}{Guid.NewGuid():N}";
    // A one-minute job must leave time for another worker to take over after early loss.
    // Healthy attempts renew independently and remain bounded by the original deadline.
    private readonly TimeSpan _workerLease = ValidateLease(workerLease ?? TimeSpan.FromSeconds(15));

    private readonly record struct RouteOutcome(bool Eligible, Exception? Failure = null, ContractActor? ApprovedHost = null);

    private sealed record RouteCheck(QueuedWorkerDispatch Dispatch, Task<RouteOutcome> Outcome)
    {
        internal bool Discard { get; set; }
    }

    private enum SweepReason { Stopped, Tick, Hint, Capacity }

    private sealed class SweepWake(TimeSpan poll) : IDisposable
    {
        private readonly PeriodicTimer _timer = new(poll);
        private readonly Channel<byte> _hint = Channel.CreateBounded<byte>(new BoundedChannelOptions(1) { SingleReader = true });
        private Task<bool>? _nextTick;
        private Task<bool>? _nextHint;

        internal void Signal() => _hint.Writer.TryWrite(0);

        // Keep the losing wait until the next pass. Traffic can advance a sweep without rearming its periodic fallback.
        internal async Task<SweepReason> WaitAsync(CancellationToken stop)
        {
            _nextTick ??= _timer.WaitForNextTickAsync(stop).AsTask();
            _nextHint ??= _hint.Reader.WaitToReadAsync(stop).AsTask();
            await Task.WhenAny(_nextTick, _nextHint);
            var reason = SweepReason.Hint;
            if (_nextTick.IsCompleted)
            {
                if (!await _nextTick) return SweepReason.Stopped;
                _nextTick = null;
                reason = SweepReason.Tick;
            }
            if (_nextHint.IsCompleted)
            {
                if (!await _nextHint) return SweepReason.Stopped;
                _hint.Reader.TryRead(out _);
                _nextHint = null;
            }
            return reason;
        }

        public void Dispose()
        {
            _timer.Dispose();
            _hint.Writer.TryComplete();
        }
    }

    // A local commit identifies the job partition. Keep at most one pending hint per partition.
    private sealed class PendingScopes(int partitions, SweepWake wake)
    {
        private readonly Lock _gate = new();
        private readonly bool[] _pending = new bool[partitions];
        private readonly Queue<int> _scopes = new();

        internal void Signal(int scope)
        {
            if ((uint)scope >= (uint)_pending.Length) return;
            if (_pending.Length == 1)
            {
                wake.Signal();
                return;
            }
            lock (_gate)
                if (Mark(scope)) wake.Signal();
        }

        // The pickup pump retains interrupted work without waking itself while it is full.
        internal void Retain(int scope)
        {
            lock (_gate) Mark(scope);
        }

        private bool Mark(int scope)
        {
            if (_pending[scope]) return false;
            _pending[scope] = true;
            _scopes.Enqueue(scope);
            return true;
        }

        internal bool HasPending
        {
            get { lock (_gate) return _scopes.Count != 0; }
        }

        internal bool TryTake(out int scope)
        {
            lock (_gate)
            {
                if (!_scopes.TryDequeue(out scope)) return false;
                _pending[scope] = false;
                return true;
            }
        }

        internal int Take(Span<int> destination)
        {
            lock (_gate)
            {
                var count = Math.Min(destination.Length, _scopes.Count);
                for (var index = 0; index < count; index++)
                {
                    var scope = _scopes.Dequeue();
                    destination[index] = scope;
                    _pending[scope] = false;
                }
                if (_scopes.Count != 0) wake.Signal();
                return count;
            }
        }

        // If a tick and a hint were ready together, the periodic sweep ran first.
        internal void SignalRemaining()
        {
            lock (_gate)
                if (_scopes.Count != 0) wake.Signal();
        }
    }

    // A negative applies only within this sweep. The normal authoritative page handles positive
    // and unknown scopes. Keep the requested set so an ownership change cannot make an omission authoritative.
    private sealed class ScopeHints(IWorkerJobStore store, string tenant, int partitions, WorkerScan scan,
        Func<int, bool>? owns, Action<Exception> reportError)
    {
        private int _first = -1;
        private int[] _scopes = [];
        private int[]? _present;

        // Avoid speculating on small sweeps. With two batches a hit saves one read and overflow costs one.
        private const int SparseThreshold = 2 * ScopeBatchSize;
        private readonly bool[]? _owned = owns is null || partitions <= SparseThreshold ? null : new bool[partitions];
        private int[]? _sparse;

        internal void Reset()
        {
            _first = -1;
            _sparse = null;
        }

        internal async ValueTask<bool> MayHaveWorkAsync(int scope, CancellationToken stop)
        {
            if (_first == -1 && _sparse is null && partitions > SparseThreshold)
            {
                // Capture ownership before the read. A newly acquired partition must use the authoritative page.
                if (_owned is not null)
                    for (var index = 0; index < partitions; index++) _owned[index] = owns!(index);
                try { _sparse = await store.ReadSparseWorkerScopesAsync(tenant, scan, stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
                catch (Exception error) { reportError(error); }
            }
            if (_sparse is not null)
                return _owned is not null && !_owned[scope] || Array.IndexOf(_sparse, scope) >= 0;
            var first = scope / ScopeBatchSize * ScopeBatchSize;
            if (first != _first)
            {
                _first = first;
                var count = Math.Min(ScopeBatchSize, partitions - first);
                var scopes = Enumerable.Range(first, count);
                _scopes = owns is null ? scopes.ToArray() : scopes.Where(owns).ToArray();
                _present = null;
                if (_scopes.Length < 2) return true;
                try { _present = await store.ReadWorkerScopesAsync(tenant, _scopes, scan, stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
                catch (Exception error) { reportError(error); }
            }
            return _present is null || Array.IndexOf(_scopes, scope) < 0 || Array.IndexOf(_present, scope) >= 0;
        }
    }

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

    internal async Task RunAsync(IWorkerJobStore store, ActorAdapter adapter, AcceptStagedResult acceptStaged, int partitions,
        Func<int, bool> owns, Func<bool> stopping, Action<Exception> reportError, TimeSpan poll, CancellationToken stop)
    {
        using var pickup = new SweepWake(poll);
        using var staged = new SweepWake(poll);
        var stagedScopes = new PendingScopes(partitions, staged);
        var queuedScopes = new PendingScopes(partitions, pickup);
        Action<int> notify = queuedScopes.Signal;
        if (Interlocked.CompareExchange(ref adapter.WakeQueued, notify, null) != null)
            throw new InvalidOperationException("The adapter already has a pickup host.");
        try
        {
            await Task.WhenAll(RunPickupAsync(store, adapter, partitions, owns, stopping, reportError, pickup, stagedScopes, queuedScopes, stop),
                RunAcceptanceAsync(store, acceptStaged, partitions, owns, stopping, reportError, staged, stagedScopes, queuedScopes, stop),
                RunMaintenanceAsync(store, partitions, stopping, reportError, poll, stop));
        }
        finally { Interlocked.CompareExchange(ref adapter.WakeQueued, null, notify); }
    }

    private async Task RunPickupAsync(IWorkerJobStore store, ActorAdapter adapter, int partitions, Func<int, bool> owns,
        Func<bool> stopping, Action<Exception> reportError, SweepWake pickup, PendingScopes staged, PendingScopes ready, CancellationToken stop)
    {
        var after = new WorkerJobIdentity?[partitions];
        var executing = new List<Task>();
        var pending = new List<RouteCheck>(RouteConcurrency);
        var routeStop = new CancellationTokenSource();
        var routeToken = routeStop.Token;
        var partition = 0;
        var reason = SweepReason.Tick;
        var resumeFullSweep = false;
        Task<SweepReason>? sweepWait = null;
        var hints = partitions > 1 && store.SupportsWorkerScopeHints
            ? new ScopeHints(store, tenant, partitions, WorkerScan.Queued, owns, reportError) : null;
        try
        {
            do
            {
                var full = reason == SweepReason.Tick || partitions == 1 || resumeFullSweep;
                var interruptedPage = false;
                var count = full ? partitions : ScopeBatchSize;
                if (full) hints?.Reset();
                await DrainRouteChecksAsync();
                var visited = 0;
                for (; visited < count && executing.Count < _localConcurrency && !stopping(); visited++)
                {
                    int scope;
                    if (full)
                    {
                        scope = partition;
                        partition = (partition + 1) % partitions;
                    }
                    else if (!ready.TryTake(out scope)) break;
                    if (!owns(scope) || stopping()) continue;
                    try
                    {
                        if (full && hints is not null && !await hints.MayHaveWorkAsync(scope, stop))
                        {
                            after[scope] = null;
                            continue;
                        }
                        var page = await store.ReadQueuedWorkerJobsAsync(tenant, scope, full ? after[scope] : null, PageSize, stop);
                        foreach (var queued in page.Jobs)
                        {
                            if (stopping() || !owns(scope)) break;
                            // Rechecking a superseded route can immediately use the permit just released.
                            while (pending.Count >= RouteConcurrency && executing.Count < _localConcurrency)
                            {
                                if (stopping() || stop.IsCancellationRequested) return;
                                await Task.WhenAny(pending.Select(check => check.Outcome)).WaitAsync(stop);
                                await DrainRouteChecksAsync();
                            }
                            if (stopping() || !owns(scope)) break;
                            if (executing.Count == _localConcurrency)
                            {
                                interruptedPage = true;
                                if (!full) ready.Retain(scope);
                                break;
                            }
                            // The page can rule out work for this sweep. Only the locked grant can authorize it.
                            if (queued.OccupiedSlots < _originLimit && !pending.Any(check => check.Dispatch.Queued.Job == queued.Job) &&
                                await store.ReadQueuedWorkerDispatchAsync(queued, stop, ReadFor(queued.Job)) is { } dispatch && !stopping() && owns(scope))
                                QueueRouteCheck(dispatch);

                            if (full) after[scope] = queued.Job;
                            await DrainRouteChecksAsync();
                        }
                        if (full && executing.Count < _localConcurrency) after[scope] = page.Next;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                    catch (Exception error) { reportError(error); }
                }
                resumeFullSweep = full && (visited < partitions || interruptedPage);
                if (executing.Count < _localConcurrency) ready.SignalRemaining();
            }
            while (!stopping() && await WaitForSweepAsync());
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            // A lookup can ignore its cancellation token. It owns no grant or store work and
            // may outlive this pump. Keep the token valid until the bounded set has returned.
            _ = FinishRouteChecksAsync(routeStop, pending);
            await Task.WhenAll(executing);
        }

        async Task<bool> WaitForSweepAsync()
        {
            // Keep the periodic wait alive if execution capacity returns first.
            var nextSweep = sweepWait ??= pickup.WaitAsync(stop);
            while (!nextSweep.IsCompleted && !stopping() && !stop.IsCancellationRequested)
            {
                if (executing.Count == _localConcurrency)
                {
                    if (!resumeFullSweep && !ready.HasPending && pending.Count == 0) break;
                    await Task.WhenAny(executing.Prepend(nextSweep));
                    if (!nextSweep.IsCompleted)
                    {
                        reason = SweepReason.Capacity;
                        return true;
                    }
                    break;
                }
                if (pending.Count == 0) break;
                // A completed route can grant on this scan. A refusal cannot start another scan.
                await Task.WhenAny(pending.Select(check => (Task)check.Outcome).Prepend(nextSweep));
                await DrainRouteChecksAsync();
            }
            reason = await nextSweep;
            sweepWait = null;
            return reason != SweepReason.Stopped;
        }

        async Task DrainRouteChecksAsync()
        {
            executing.RemoveAll(task => task.IsCompleted);
            while (executing.Count < _localConcurrency && !stopping() && !stop.IsCancellationRequested)
            {
                var index = pending.FindIndex(check => check.Outcome.IsCompleted);
                if (index < 0) break;
                var check = pending[index];
                pending.RemoveAt(index);
                var dispatch = check.Dispatch;
                var result = await check.Outcome;
                if (result.Failure is { } failure) reportError(failure);
                var scope = dispatch.Queued.Job.Partition;
                if (!result.Eligible || !owns(scope) || stopping()) continue;
                try
                {
                    stop.ThrowIfCancellationRequested();
                    if (check.Discard)
                    {
                        // This page already advanced past the job. Re-read its exact prior attempt
                        // and recheck eligibility now that capacity is free.
                        if (await store.ReadQueuedWorkerDispatchAsync(dispatch.Queued, stop, ReadFor(dispatch.Queued.Job)) is { } refreshed &&
                            owns(scope) && !stopping())
                            QueueRouteCheck(refreshed);
                        continue;
                    }
                    if (HostSlots is { } slots && !slots.Wait(0))
                    {
                        // Only the grant loop waits. Acceptance, expiry and renewal continue.
                        // A delayed route no longer authorizes a grant, even for the same owner.
                        foreach (var other in pending) other.Discard = true;
                        check.Discard = true;
                        pending.Add(check);
                        await slots.WaitAsync(stop);
                        slots.Release();
                        continue;
                    }
                    var transferred = false;
                    try
                    {
                        if (await store.TryGrantDispatchedWorkerJobAsync(dispatch, WorkerFor(dispatch), _originLimit, _workerLease, stop) is { } grant)
                        {
                            executing.Add(Task.Run(async () =>
                            {
                                try { await ExecuteAsync(store, adapter, dispatch, grant, result.ApprovedHost, stopping, reportError, staged, stop); }
                                finally { HostSlots?.Release(); }
                            }));
                            transferred = true;
                        }
                    }
                    finally
                    {
                        if (!transferred) HostSlots?.Release();
                    }

                    // Pending checks do not authorize a later grant after execution capacity fills.
                    if (executing.Count == _localConcurrency)
                        foreach (var other in pending) other.Discard = true;
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
                catch (Exception error) { reportError(error); }
            }
        }

        void QueueRouteCheck(QueuedWorkerDispatch dispatch)
        {
            stop.ThrowIfCancellationRequested();
            // The lookup itself may run synchronously. Keep it off the pickup pump.
            pending.Add(new(dispatch, Task.Run(() => CheckRouteAsync(dispatch, routeToken))));
        }
    }

    private WorkerDispatchRead ReadFor(WorkerJobIdentity job)
    {
        if (new Kernel.Runtime.InstanceRef(job.Actor).ChildAddress)
            return attachedModel is not null && CreationProtocol.IsPhysicalAddress(job.Actor)
                ? new(WorkerDispatchContent.IncludeChildBirth, attachedModel) : default;
        return new(unpinnedModel is null ? WorkerDispatchContent.PublishedOnly : WorkerDispatchContent.IncludeState,
            unpinnedModel, hostModel);
    }

    private async Task<RouteOutcome> CheckRouteAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested) return default;
            var read = ReadFor(dispatch.Queued.Job);
            if (!read.Matches(dispatch.Executable, dispatch.Model)) return default;
            var child = dispatch.Binding.Generated is not null || dispatch.DetachedOrigin is not null;
            if (child != (dispatch.Executable is null && read.Content == WorkerDispatchContent.IncludeChildBirth)) return default;
            if (!child && dispatch.Executable is null && read.HostModel is not null && dispatch.Model == read.HostModel)
            {
                if (BindHost is null) return default;
                var handler = await BindHost(dispatch, token);
                return new(handler is not null && handler.Type == dispatch.Model && !token.IsCancellationRequested, ApprovedHost: handler);
            }
            var eligible = await canExecute(dispatch, token);
            return new(eligible && !token.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return default; }
        catch (Exception error) { return new(false, error); }
    }

    private static async Task FinishRouteChecksAsync(CancellationTokenSource routeStop, List<RouteCheck> pending)
    {
        using (routeStop)
        {
            try { await routeStop.CancelAsync(); }
            catch (AggregateException) { } // A route's cancellation callback cannot fault a stopped pump.
            await Task.WhenAll(pending.Select(check => check.Outcome));
        }
    }

    private async Task RunAcceptanceAsync(IWorkerJobStore store, AcceptStagedResult acceptStaged, int partitions, Func<int, bool> owns,
        Func<bool> stopping, Action<Exception> reportError, SweepWake staged, PendingScopes stagedScopes, PendingScopes pickup, CancellationToken stop)
    {
        var after = new WorkerJobIdentity?[partitions];
        var signalled = new int[Math.Min(partitions, ScopeBatchSize)];
        var hints = partitions > 1 && store.SupportsWorkerScopeHints
            ? new ScopeHints(store, tenant, partitions, WorkerScan.Staged, owns, reportError) : null;
        var reason = SweepReason.Tick;
        try
        {
            while (!stopping() && reason != SweepReason.Stopped)
            {
                var fullSweep = reason == SweepReason.Tick || partitions == 1;
                if (fullSweep) hints?.Reset();
                var scopeCount = fullSweep ? partitions : stagedScopes.Take(signalled);
                for (var index = 0; index < scopeCount && !stopping(); index++)
                {
                    var scope = fullSweep ? index : signalled[index];
                    if (!owns(scope))
                    {
                        if (fullSweep) after[scope] = null;
                        continue;
                    }
                    try
                    {
                        if (fullSweep && hints is not null && !await hints.MayHaveWorkAsync(scope, stop))
                        {
                            after[scope] = null;
                            continue;
                        }
                        // A new staged row may sort before the periodic cursor. A hint can
                        // read one leading page without moving the periodic sweep's position.
                        var page = await store.ReadStagedWorkerCompletionsAsync(tenant, scope, fullSweep ? after[scope] : null, PageSize, stop);
                        foreach (var grant in page.Grants)
                        {
                            if (!owns(scope) || stopping()) break;
                            // Accepted and AlreadyAccepted require no second application. A refusal leaves
                            // any eligible staged row discoverable on a later pass or by the successor.
                            if (await acceptStaged(grant, ReceiptRetention, stop) == WorkerResultDisposition.Accepted)
                                pickup.Signal(grant.Job.Partition);
                        }
                        if (fullSweep) after[scope] = page.Next;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                    catch (Exception error) { reportError(error); }
                }
                if (fullSweep) stagedScopes.SignalRemaining();
                if (stopping()) return;
                reason = await staged.WaitAsync(stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task RunMaintenanceAsync(IWorkerJobStore store, int partitions, Func<bool> stopping,
        Action<Exception> reportError, TimeSpan poll, CancellationToken stop)
    {
        Task cleanup = Task.CompletedTask;
        try
        {
            if (SharedMaintenance is { } shared)
                await Task.WhenAll(shared.RunReceiptCleanupAsync(PollReceiptsAsync, stop),
                    shared.RunExpiryAsync(partitions, SweepAsync, stop));
            else
                await SweepAsync(new ActiveWorkerCursor?[partitions]);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { if (SharedMaintenance is null) await cleanup; }

        async Task SweepAsync(ActiveWorkerCursor?[] after)
        {
            if (stopping()) return;
            using var timer = new PeriodicTimer(poll);
            var hints = partitions > 1 && store.SupportsWorkerScopeHints
                ? new ScopeHints(store, tenant, partitions, WorkerScan.Assigned, null, reportError) : null;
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
                            if ((self || SharesJobOrigin is not null && grant.Job.Actor != grant.Origin.Actor) &&
                                grant.Worker.StartsWith(prefix, StringComparison.Ordinal) &&
                                Guid.TryParseExact(grant.Worker.AsSpan(prefix.Length), "N", out _))
                                await store.TryExpireWorkerGrantAsync(grant, stop);
                        }
                        after[scope] = page.Next;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                    catch (Exception error) { reportError(error); }
                }
                if (SharedMaintenance is null) await StartCleanupAsync();
            }
            while (!stopping() && await timer.WaitForNextTickAsync(stop));
        }

        async Task PollReceiptsAsync()
        {
            using var timer = new PeriodicTimer(poll);
            try
            {
                while (!stopping())
                {
                    await StartCleanupAsync();
                    if (stopping() || !await timer.WaitForNextTickAsync(stop)) return;
                }
            }
            finally { await cleanup; }
        }

        // A slow cleanup call skips subsequent ticks while it still owns the permit.
        async Task StartCleanupAsync()
        {
            if (!cleanup.IsCompleted || stopping()) return;
            await cleanup;
            cleanup = Task.Run(CleanupAsync);
        }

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

    private async Task ExecuteAsync(IWorkerJobStore store, ActorAdapter adapter, QueuedWorkerDispatch dispatch,
        WorkerJobGrant grant, ContractActor? approvedHost, Func<bool> stopping, Action<Exception> reportError, PendingScopes staged, CancellationToken stop)
    {
        try
        {
            if (stopping()) return;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var now = await store.ReadWorkerTimeAsync(stop);
            if (grant.LeaseUntil <= now) return;
            deadline.CancelAfter(TimeSpan.FromMilliseconds(grant.LeaseUntil - now));

            // A synchronous handler can run before the entry call returns its task.
            var invocationGrant = grant;
            var invocation = Task.Run(() => store.TryExecuteQualifiedWorkerJobAsync(
                invocationGrant, WorkerFor(dispatch), adapter, deadline.Token, dispatch.TicketPayload, dispatch.Binding, approvedHost), deadline.Token);
            // Staging checks the current lease in the store. A slow renewal must not
            // keep a finished callback from reporting under its still-live attempt.
            var renewal = RenewAsync(grant);
            try
            {
                if (await invocation is { } result &&
                    await store.StageWorkerCompletionAsync(invocationGrant, result, deadline.Token) == StageWorkerCompletion.Staged)
                    staged.Signal(invocationGrant.Job.Partition);
            }
            finally { await renewal; }

            async Task RenewAsync(WorkerJobGrant current)
            {
                using var renew = new PeriodicTimer(_workerLease / 3);
                while (!invocation.IsCompleted && !deadline.IsCancellationRequested)
                {
                    var tick = renew.WaitForNextTickAsync().AsTask();
                    if (await Task.WhenAny(invocation, tick) == invocation) break;
                    try
                    {
                        if (await store.TryRenewWorkerGrantAsync(current, _workerLease, deadline.Token) is { } renewed &&
                            renewed.LeaseUntil > current.LeaseUntil)
                        {
                            current = renewed;
                            var sampled = await store.ReadWorkerTimeAsync(deadline.Token);
                            deadline.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(0, current.LeaseUntil - sampled)));
                        }
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested) { break; }
                    catch (Exception error) { reportError(error); }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { reportError(error); }
    }
}
