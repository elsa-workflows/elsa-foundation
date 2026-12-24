using Kernel.Durable;

namespace Kernel.Native.Run;

internal static class WorkerMaintenanceChecks
{
    internal static async Task<int> RunAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var initialOwner = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        using var stoppedStandby = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var stop = budget.Token;
        var maintenance = new QualifiedWorkerPickup.TenantMaintenance();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupError = new InvalidOperationException("held cleanup failed");
        var next = new ActiveWorkerCursor("after-the-first-page", 1, 24);

        var expiry = maintenance.RunExpiryAsync(2, after =>
        {
            Check(after is [null, null], "the opened store starts with two empty cursors");
            after[1] = next;
            entered.SetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, initialOwner.Token);
        }, initialOwner.Token);
        await entered.Task.WaitAsync(stop);

        var cleanup = maintenance.RunReceiptCleanupAsync(async () =>
        {
            cleanupEntered.SetResult();
            await finishCleanup.Task.WaitAsync(stop);
            throw cleanupError;
        }, stop);
        try
        {
            await cleanupEntered.Task.WaitAsync(stop);
            var standby = maintenance.RunExpiryAsync(2, _ =>
                throw new InvalidOperationException("a stopped standby ran an expiry scan"), stoppedStandby.Token);
            await stoppedStandby.CancelAsync();
            await ExpectStopAsync(standby, stoppedStandby.Token);

            var successorEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var successor = maintenance.RunExpiryAsync(2, after =>
            {
                Check(after is [null, var saved] && saved == next, "the current cursor survives expiry-owner handoff");
                successorEntered.SetResult();
                return Task.CompletedTask;
            }, stop);
            Check(!successorEntered.Task.IsCompleted, "only one live owner scans the tenant at a time");

            // These represent separate openings even when one uses the same tenant name.
            await AssertIndependentAsync(new QualifiedWorkerPickup.TenantMaintenance(), "another host for this tenant");
            await AssertIndependentAsync(new QualifiedWorkerPickup.TenantMaintenance(), "another tenant");

            await initialOwner.CancelAsync();
            await ExpectStopAsync(expiry, initialOwner.Token);
            await successor.WaitAsync(stop);
            Check(successorEntered.Task.IsCompleted && !cleanup.IsCompleted, "expiry hands off while the old receipt response is held");
            var receiptSuccessorEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var receiptSuccessor = maintenance.RunReceiptCleanupAsync(() =>
            {
                receiptSuccessorEntered.SetResult();
                return Task.CompletedTask;
            }, stop);
            Check(!receiptSuccessorEntered.Task.IsCompleted, "a held receipt operation excludes another receipt owner");
            finishCleanup.SetResult();
            await receiptSuccessor.WaitAsync(stop);
            Check(receiptSuccessorEntered.Task.IsCompleted, "a throwing receipt cleanup releases its permit");
        }
        finally
        {
            await initialOwner.CancelAsync();
            finishCleanup.TrySetResult();
            try { await cleanup.WaitAsync(stop); }
            catch (InvalidOperationException failure) when (ReferenceEquals(failure, cleanupError)) { }
        }

        return 0;

        async Task AssertIndependentAsync(QualifiedWorkerPickup.TenantMaintenance separate, string name)
        {
            var expiryRan = false;
            var cleanupRan = false;
            await separate.RunExpiryAsync(1, after =>
            {
                expiryRan = after is [null];
                return Task.CompletedTask;
            }, stop).WaitAsync(stop);
            await separate.RunReceiptCleanupAsync(() =>
            {
                cleanupRan = true;
                return Task.CompletedTask;
            }, stop).WaitAsync(stop);
            Check(expiryRan && cleanupRan, $"{name} has independent expiry and cleanup");
        }
    }

    private static async Task ExpectStopAsync(Task task, CancellationToken stop)
    {
        try { await task; }
        catch (OperationCanceledException error) when (error.CancellationToken == stop) { return; }
        throw new InvalidOperationException("The stopped owner did not observe its own cancellation.");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("ok " + message);
    }
}
