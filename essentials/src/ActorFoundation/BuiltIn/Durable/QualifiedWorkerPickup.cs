using System.Threading.Channels;

namespace Kernel.Durable;

// The private host enrolls one tenant and its local default pool. Route selection may inspect the
// committed arguments and executable, but it does not enter the callback or hold a database lock.
internal sealed class QualifiedWorkerPickup(string tenant,
    Func<QueuedWorkerDispatch, CancellationToken, ValueTask<bool>> canExecute, TimeSpan? workerLease = null)
{
    internal const int ScopeBatchSize = 64;
    private const int PageSize = 24;
    private const int LocalConcurrency = 2;
    private const int RouteConcurrency = LocalConcurrency;
    private const int OriginLimit = 2;
    private const string LocalWorkerPrefix = "local-";
    private static readonly TimeSpan ReceiptRetention = TimeSpan.FromMinutes(2);
    private readonly string _worker = $"{LocalWorkerPrefix}{Guid.NewGuid():N}";
    // A one-minute job must leave time for another worker to take over after early loss.
    // Healthy attempts renew independently and remain bounded by the original deadline.
    private readonly TimeSpan _workerLease = ValidateLease(workerLease ?? TimeSpan.FromSeconds(15));

    private readonly record struct RouteOutcome(bool Eligible, Exception? Failure = null);

    private sealed record RouteCheck(QueuedWorkerDispatch Dispatch, Task<RouteOutcome> Outcome)
    {
        internal bool Discard { get; set; }
    }

    private sealed class SweepWake(TimeSpan poll) : IDisposable
    {
        private readonly PeriodicTimer _timer = new(poll);
        private readonly Channel<byte> _hint = Channel.CreateBounded<byte>(new BoundedChannelOptions(1) { SingleReader = true });
        private Task<bool>? _nextTick;
        private Task<bool>? _nextHint;

        internal void Signal() => _hint.Writer.TryWrite(0);

        // Keep the losing wait until the next pass. Traffic can advance a sweep without rearming its periodic fallback.
        internal async Task<bool> WaitAsync(CancellationToken stop)
        {
            _nextTick ??= _timer.WaitForNextTickAsync(stop).AsTask();
            _nextHint ??= _hint.Reader.WaitToReadAsync(stop).AsTask();
            await Task.WhenAny(_nextTick, _nextHint);
            if (_nextTick.IsCompleted)
            {
                if (!await _nextTick) return false;
                _nextTick = null;
            }
            if (_nextHint.IsCompleted)
            {
                if (!await _nextHint) return false;
                _hint.Reader.TryRead(out _);
                _nextHint = null;
            }
            return true;
        }

        public void Dispose()
        {
            _timer.Dispose();
            _hint.Writer.TryComplete();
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

        internal void Reset() => _first = -1;

        internal async ValueTask<bool> MayHaveWorkAsync(int scope, CancellationToken stop)
        {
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
        await Task.WhenAll(RunPickupAsync(store, adapter, partitions, owns, stopping, reportError, pickup, staged, stop),
            RunAcceptanceAsync(store, acceptStaged, partitions, owns, stopping, reportError, staged, pickup, stop),
            RunExpiryAsync(store, partitions, stopping, reportError, poll, stop));
    }

    private async Task RunPickupAsync(IWorkerJobStore store, ActorAdapter adapter, int partitions, Func<int, bool> owns,
        Func<bool> stopping, Action<Exception> reportError, SweepWake pickup, SweepWake staged, CancellationToken stop)
    {
        var after = new WorkerJobIdentity?[partitions];
        var executing = new List<Task>(LocalConcurrency);
        var pending = new List<RouteCheck>(RouteConcurrency);
        var routeStop = new CancellationTokenSource();
        var routeToken = routeStop.Token;
        var partition = 0;
        var hints = partitions > 1 && store.SupportsWorkerScopeHints
            ? new ScopeHints(store, tenant, partitions, WorkerScan.Queued, owns, reportError) : null;
        try
        {
            do
            {
                hints?.Reset();
                executing.RemoveAll(task => task.IsCompleted);
                await DrainRouteChecksAsync();
                for (var visited = 0; visited < partitions && executing.Count < LocalConcurrency; visited++)
                {
                    var scope = partition;
                    partition = (partition + 1) % partitions;
                    if (!owns(scope) || stopping()) continue;
                    try
                    {
                        if (hints is not null && !await hints.MayHaveWorkAsync(scope, stop))
                        {
                            after[scope] = null;
                            continue;
                        }
                        var page = await store.ReadQueuedWorkerJobsAsync(tenant, scope, after[scope], PageSize, stop);
                        foreach (var queued in page.Jobs)
                        {
                            if (stopping() || !owns(scope)) break;
                            // Rechecking a superseded route can immediately use the permit just released.
                            while (pending.Count >= RouteConcurrency && executing.Count < LocalConcurrency)
                            {
                                if (stopping() || stop.IsCancellationRequested) return;
                                await Task.WhenAny(pending.Select(check => check.Outcome)).WaitAsync(stop);
                                await DrainRouteChecksAsync();
                            }
                            if (executing.Count == LocalConcurrency || stopping() || !owns(scope)) break;
                            if (!pending.Any(check => check.Dispatch.Queued.Job == queued.Job) &&
                                await store.ReadQueuedWorkerDispatchAsync(queued, stop) is { } dispatch && !stopping() && owns(scope))
                                QueueRouteCheck(dispatch);

                            after[scope] = queued.Job;
                            await DrainRouteChecksAsync();
                            if (executing.Count == LocalConcurrency) break;
                        }
                        if (executing.Count < LocalConcurrency) after[scope] = page.Next;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                    catch (Exception error) { reportError(error); }
                }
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
            // A completed lookup can wake the grant pump, but only the existing poll or an
            // ordinary pickup hint starts a fresh scan. Refusals alone cannot drive a hot loop.
            var nextSweep = pickup.WaitAsync(stop);
            while (!nextSweep.IsCompleted && pending.Count != 0 && executing.Count < LocalConcurrency &&
                !stopping() && !stop.IsCancellationRequested)
            {
                // A single wait detaches the losing registrations when either source wins.
                await Task.WhenAny(pending.Select(check => (Task)check.Outcome).Prepend(nextSweep));
                await DrainRouteChecksAsync();
            }
            return await nextSweep;
        }

        async Task DrainRouteChecksAsync()
        {
            executing.RemoveAll(task => task.IsCompleted);
            while (executing.Count < LocalConcurrency && !stopping() && !stop.IsCancellationRequested)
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
                        if (await store.ReadQueuedWorkerDispatchAsync(dispatch.Queued, stop) is { } refreshed &&
                            owns(scope) && !stopping())
                            QueueRouteCheck(refreshed);
                        continue;
                    }
                    if (await store.TryGrantDispatchedWorkerJobAsync(dispatch, _worker, OriginLimit, _workerLease, stop) is { } grant)
                        executing.Add(Task.Run(() => ExecuteAsync(store, adapter, dispatch, grant, stopping, reportError, staged, stop)));

                    // Pending checks do not authorize a later grant after execution capacity fills.
                    if (executing.Count == LocalConcurrency)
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

    private async Task<RouteOutcome> CheckRouteAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested) return default;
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
        Func<bool> stopping, Action<Exception> reportError, SweepWake staged, SweepWake pickup, CancellationToken stop)
    {
        var after = new WorkerJobIdentity?[partitions];
        var hints = partitions > 1 && store.SupportsWorkerScopeHints
            ? new ScopeHints(store, tenant, partitions, WorkerScan.Staged, owns, reportError) : null;
        try
        {
            do
            {
                hints?.Reset();
                for (var scope = 0; scope < partitions && !stopping(); scope++)
                {
                    if (!owns(scope)) { after[scope] = null; continue; }
                    try
                    {
                        if (hints is not null && !await hints.MayHaveWorkAsync(scope, stop))
                        {
                            after[scope] = null;
                            continue;
                        }
                        var page = await store.ReadStagedWorkerCompletionsAsync(tenant, scope, after[scope], PageSize, stop);
                        foreach (var grant in page.Grants)
                        {
                            if (!owns(scope) || stopping()) break;
                            // Accepted and AlreadyAccepted require no second application. A refusal leaves
                            // any eligible staged row discoverable on a later pass or by the successor.
                            if (await acceptStaged(grant, ReceiptRetention, stop) == WorkerResultDisposition.Accepted)
                                pickup.Signal();
                        }
                        after[scope] = page.Next;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                    catch (Exception error) { reportError(error); }
                }
            }
            while (!stopping() && await staged.WaitAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task RunExpiryAsync(IWorkerJobStore store, int partitions, Func<bool> stopping,
        Action<Exception> reportError, TimeSpan poll, CancellationToken stop)
    {
        var after = new ActiveWorkerCursor?[partitions];
        using var timer = new PeriodicTimer(poll);
        Task cleanup = Task.CompletedTask;
        var hints = partitions > 1 && store.SupportsWorkerScopeHints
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
                            if (grant.Job.Partition == grant.Origin.Partition && grant.Job.Actor == grant.Origin.Actor &&
                                grant.Job.Creation == grant.Origin.Creation && grant.Worker.StartsWith(LocalWorkerPrefix, StringComparison.Ordinal) &&
                                Guid.TryParseExact(grant.Worker.AsSpan(LocalWorkerPrefix.Length), "N", out _))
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

    private async Task ExecuteAsync(IWorkerJobStore store, ActorAdapter adapter, QueuedWorkerDispatch dispatch,
        WorkerJobGrant grant, Func<bool> stopping, Action<Exception> reportError, SweepWake staged, CancellationToken stop)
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
                invocationGrant, _worker, adapter, deadline.Token, dispatch.TicketPayload, dispatch.Binding), deadline.Token);
            // Staging checks the current lease in the store. A slow renewal must not
            // keep a finished callback from reporting under its still-live attempt.
            var renewal = RenewAsync(grant);
            try
            {
                if (await invocation is { } result &&
                    await store.StageWorkerCompletionAsync(invocationGrant, result, deadline.Token) == StageWorkerCompletion.Staged)
                    staged.Signal();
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
