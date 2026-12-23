using System.Threading.Channels;

namespace Kernel.EntityFramework;

// The private host enrolls one tenant and its local default pool. Route selection may inspect the
// committed arguments and executable, but it does not enter the callback or hold a database lock.
internal sealed class QualifiedWorkerPickup(string tenant,
    Func<EfStore.QueuedWorkerDispatch, CancellationToken, ValueTask<bool>> canExecute, TimeSpan? workerLease = null)
{
    private const int PageSize = 24;
    private const int LocalConcurrency = 2;
    private const int OriginLimit = 2;
    private const string LocalWorkerPrefix = "local-";
    private static readonly TimeSpan ReceiptRetention = TimeSpan.FromMinutes(2);
    private readonly string _worker = $"{LocalWorkerPrefix}{Guid.NewGuid():N}";
    private readonly TimeSpan _workerLease = ValidateLease(workerLease ?? TimeSpan.FromMinutes(1));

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

    private static TimeSpan ValidateLease(TimeSpan lease)
    {
        if (lease < TimeSpan.FromMilliseconds(3) || lease > TimeSpan.FromMilliseconds(int.MaxValue))
            throw new ArgumentOutOfRangeException(nameof(lease));
        return lease;
    }

    internal async Task RunAsync(EfStore store, ActorAdapter adapter, QualifiedWorkerResults results, int partitions,
        Func<int, bool> owns, Func<bool> stopping, Action<Exception> reportError, TimeSpan poll, CancellationToken stop)
    {
        using var pickup = new SweepWake(poll);
        using var staged = new SweepWake(poll);
        await Task.WhenAll(RunPickupAsync(store, adapter, partitions, owns, stopping, reportError, pickup, staged, stop),
            RunAcceptanceAsync(store, results, partitions, owns, stopping, reportError, staged, pickup, stop),
            RunExpiryAsync(store, partitions, stopping, reportError, poll, stop));
    }

    private async Task RunPickupAsync(EfStore store, ActorAdapter adapter, int partitions, Func<int, bool> owns,
        Func<bool> stopping, Action<Exception> reportError, SweepWake pickup, SweepWake staged, CancellationToken stop)
    {
        async ValueTask<bool> CanRouteAsync(EfStore.QueuedWorkerDispatch dispatch)
        {
            try { return await canExecute(dispatch, stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                // Leave this job queued for the next sweep without blocking other routes on the page.
                reportError(error);
                return false;
            }
        }

        var after = new EfStore.WorkerJobIdentity?[partitions];
        var executing = new List<Task>(LocalConcurrency);
        var partition = 0;
        try
        {
            do
            {
                executing.RemoveAll(task => task.IsCompleted);
                for (var visited = 0; visited < partitions && executing.Count < LocalConcurrency; visited++)
                {
                    var scope = partition;
                    partition = (partition + 1) % partitions;
                    if (!owns(scope) || stopping()) continue;
                    try
                    {
                        var page = await store.ReadQueuedWorkerJobsAsync(tenant, scope, after[scope], PageSize, stop);
                        foreach (var queued in page.Jobs)
                        {
                            if (stopping() || !owns(scope)) break;
                            if (await store.ReadQueuedWorkerDispatchAsync(queued, stop) is { } dispatch &&
                                await CanRouteAsync(dispatch) && !stopping() && owns(scope) &&
                                await store.TryGrantDispatchedWorkerJobAsync(dispatch, _worker, OriginLimit, _workerLease, stop) is { } grant)
                                executing.Add(Task.Run(() => ExecuteAsync(store, adapter, dispatch, grant, stopping, reportError, staged, stop)));

                            after[scope] = queued.Job;
                            if (executing.Count == LocalConcurrency) break;
                        }
                        if (executing.Count < LocalConcurrency) after[scope] = page.Next;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                    catch (Exception error) { reportError(error); }
                }
            }
            while (!stopping() && await pickup.WaitAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { await Task.WhenAll(executing); }
    }

    private async Task RunAcceptanceAsync(EfStore store, QualifiedWorkerResults results, int partitions, Func<int, bool> owns,
        Func<bool> stopping, Action<Exception> reportError, SweepWake staged, SweepWake pickup, CancellationToken stop)
    {
        var after = new EfStore.WorkerJobIdentity?[partitions];
        try
        {
            do
            {
                for (var scope = 0; scope < partitions && !stopping(); scope++)
                {
                    if (!owns(scope)) { after[scope] = null; continue; }
                    try
                    {
                        var page = await store.ReadStagedWorkerCompletionsAsync(tenant, scope, after[scope], PageSize, stop);
                        foreach (var grant in page.Grants)
                        {
                            if (!owns(scope) || stopping()) break;
                            // Accepted and AlreadyAccepted require no second application. A refusal leaves
                            // any eligible staged row discoverable on a later pass or by the successor.
                            if (await results.AcceptStagedAsync(grant, ReceiptRetention, stop) == WorkerResultDisposition.Accepted)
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

    private async Task RunExpiryAsync(EfStore store, int partitions, Func<bool> stopping,
        Action<Exception> reportError, TimeSpan poll, CancellationToken stop)
    {
        var after = new EfStore.ActiveWorkerCursor?[partitions];
        using var timer = new PeriodicTimer(poll);
        try
        {
            do
            {
                for (var scope = 0; scope < partitions && !stopping(); scope++)
                {
                    try
                    {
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
            }
            while (!stopping() && await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task ExecuteAsync(EfStore store, ActorAdapter adapter, EfStore.QueuedWorkerDispatch dispatch,
        EfStore.WorkerJobGrant grant, Func<bool> stopping, Action<Exception> reportError, SweepWake staged, CancellationToken stop)
    {
        try
        {
            if (stopping()) return;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var now = await store.ReadRootTimedJobPublicationTimeAsync(stop);
            if (grant.LeaseUntil <= now) return;
            deadline.CancelAfter(TimeSpan.FromMilliseconds(grant.LeaseUntil - now));

            // A synchronous handler can run before the entry call returns its task.
            var invocationGrant = grant;
            var invocation = Task.Run(() => store.TryExecuteQualifiedWorkerJobAsync(
                invocationGrant, _worker, adapter, deadline.Token, dispatch.TicketPayload), deadline.Token);
            using var renew = new PeriodicTimer(_workerLease / 3);
            while (!invocation.IsCompleted && !deadline.IsCancellationRequested)
            {
                var tick = renew.WaitForNextTickAsync().AsTask();
                if (await Task.WhenAny(invocation, tick) == invocation) break;
                try
                {
                    if (await store.TryRenewWorkerGrantAsync(grant, _workerLease, deadline.Token) is { } renewed &&
                        renewed.LeaseUntil > grant.LeaseUntil)
                    {
                        grant = renewed;
                        now = await store.ReadRootTimedJobPublicationTimeAsync(deadline.Token);
                        deadline.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(0, grant.LeaseUntil - now)));
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested) { break; }
                catch (Exception error) { reportError(error); }
            }
            if (await invocation is { } result &&
                await store.StageWorkerCompletionAsync(grant, result, deadline.Token) == EfStore.StageWorkerCompletion.Staged)
                staged.Signal();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { reportError(error); }
    }
}
