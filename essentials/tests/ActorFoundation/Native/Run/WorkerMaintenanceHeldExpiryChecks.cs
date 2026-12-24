using System.Collections.Concurrent;
using Kernel.Durable;

namespace Kernel.Native.Run;

internal static partial class WorkerStagedWakeChecks
{
    internal static async Task<int> RunHeldExpiryAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var first = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        using var second = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var firstExpiry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseExpiry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tailRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPickup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var receiptDeleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var successorCursor = new TaskCompletionSource<ActiveWorkerCursor?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shared = new QualifiedWorkerPickup.TenantMaintenance();
        var errors = new ConcurrentQueue<Exception>();
        var next = new ActiveWorkerCursor("after-the-held-page", 1, 24);
        var receiptCalls = 0;
        var secondExpiryCalls = 0;

        var firstLoop = StartOwner(true, first.Token);
        var secondLoop = Task.CompletedTask;
        try
        {
            await firstExpiry.Task.WaitAsync(budget.Token);
            secondLoop = StartOwner(false, second.Token);
            await secondPickup.Task.WaitAsync(budget.Token);
            Console.WriteLine("held expiry read and second owner pickup are both observed");
            try { await receiptDeleted.Task.WaitAsync(budget.Token); }
            catch (OperationCanceledException) when (budget.IsCancellationRequested)
            {
                throw new InvalidOperationException("Receipt cleanup did not run while the expiry read was held.");
            }
            Check(!releaseExpiry.Task.IsCompleted && Volatile.Read(ref secondExpiryCalls) == 0 &&
                  Volatile.Read(ref receiptCalls) == 1, "one receipt completed before release without a second expiry scan");

            releaseExpiry.SetResult();
            await tailRead.Task.WaitAsync(budget.Token);
            await first.CancelAsync();
            Check(await successorCursor.Task.WaitAsync(budget.Token) == next, "the successor reads the cursor from the released page");
        }
        finally
        {
            await first.CancelAsync();
            await second.CancelAsync();
            releaseExpiry.TrySetResult();
            await Task.WhenAll(firstLoop, secondLoop);
        }

        Check(errors.IsEmpty, "both maintenance owners stopped without callback or store errors");
        return 0;

        Task StartOwner(bool initial, CancellationToken stop)
        {
            var store = new Store((partition, after, limit, token) => ReadExpiryAsync(initial, partition, after, limit, token), DeleteReceiptAsync);
            var adapter = new ActorAdapter(new Headers(), new Actor(), store.WorkerIssuer, key => key, rootTimedJobClock: store.ReadWorkerTimeAsync);
            var pickup = new QualifiedWorkerPickup(Tenant, (_, _) => throw Unexpected()) { SharedMaintenance = shared };
            return pickup.RunAsync(store, adapter, store.AcceptAsync, 2, _ =>
            {
                if (!initial) secondPickup.TrySetResult();
                return false;
            }, () => stop.IsCancellationRequested, errors.Enqueue, TimeSpan.FromMinutes(1), stop);
        }

        async Task<ExpiredWorkerGrantPage> ReadExpiryAsync(bool initial, int partition, ActiveWorkerCursor? after, int limit,
            CancellationToken stop)
        {
            Check(limit == 24, "expiry still reads a bounded page");
            if (!initial)
            {
                Interlocked.Increment(ref secondExpiryCalls);
                if (partition == 0) successorCursor.TrySetResult(after);
            }
            else if (partition == 0)
            {
                firstExpiry.SetResult();
                await releaseExpiry.Task.WaitAsync(stop);
                return new([], next);
            }
            else tailRead.TrySetResult();
            return new([], null);
        }

        async Task<int> DeleteReceiptAsync(int limit, CancellationToken stop)
        {
            Check(limit == 64, "receipt cleanup still uses its bounded page");
            if (Interlocked.Increment(ref receiptCalls) != 1) return 0;
            await firstExpiry.Task.WaitAsync(stop);
            await secondPickup.Task.WaitAsync(stop);
            receiptDeleted.SetResult();
            return 1;
        }
    }
}
