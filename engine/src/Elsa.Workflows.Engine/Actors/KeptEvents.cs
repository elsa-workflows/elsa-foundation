using Elsa.Actors.Admissions;
namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// The rules of events that are kept for a while: a workflow that begins to wait gets those that were there before it, and an event goes once its
/// time is over. A host does this in the background.
/// </summary>
internal sealed class KeptEvents(IDeliveryStore store)
{
    /// <summary>The most events that one step cleans up.</summary>
    internal const int CleanupPage = 100;

    private const int DeliveryPage = 1_000;

    /// <summary>Goes on until <paramref name="stop"/>. An error is reported, and the work is tried again.</summary>
    internal async Task RunAsync(Action<Exception> report, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var progressed = false;
            try
            {
                progressed = await CatchUpAsync(stop);
                progressed |= await CleanUpAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception error) { report(error); }
            await Task.Delay(progressed ? TimeSpan.FromMilliseconds(20) : TimeSpan.FromSeconds(1), stop);
        }
    }

    /// <summary>
    /// Lets one wait look at the next events that were there before it, and delivers the first that it is entitled to. False when there was nothing
    /// to do.
    /// </summary>
    internal async Task<bool> CatchUpAsync(CancellationToken token)
    {
        var wait = await store.RunAsync((transaction, ct) => transaction.FindWaitBehindAsync(ct), token, readOnly: true);
        return wait is not null && await store.RunAsync((transaction, ct) => CatchUpAsync(transaction, wait, ct), token);
    }

    private static async Task<bool> CatchUpAsync(IKeptEventTransaction transaction, WaitBehind wait, CancellationToken token)
    {
        await transaction.LockEventKeysAsync([wait.Key], token);
        if (await transaction.HoldWaitBehindAsync(wait, token) is not { } unseen) return false;
        if (unseen.Receiver is not { } receiver)
        {
            await transaction.ForgetUnseenEventsAsync(wait, token);
            return true;
        }
        var (next, seen) = await transaction.FindUnseenEventAsync(unseen, token);
        (string, InboxRow)? delivery = next is null || await transaction.IsSkippedAsync(receiver, wait.Key, next.Id, token) ? null
            : (next.Occurrence, EventMessages.Create(receiver, wait.Key, next.Id, next.Occurrence, next.Payload, next.KeepUntil));
        await transaction.AdvanceWaitAsync(wait, seen, delivery, token);
        return true;
    }

    /// <summary>Cleans up a page of events whose time is over. False when there was nothing to do.</summary>
    internal async Task<bool> CleanUpAsync(CancellationToken token)
    {
        var found = await store.RunAsync(async (transaction, ct) =>
            await transaction.ReadExpiredEventsAsync(await transaction.ReadClockAsync(ct), among: null, CleanupPage, ct), token, readOnly: true);
        return found.Count > 0 && await store.RunAsync((transaction, ct) => CleanUpAsync(transaction, found, ct), token);
    }

    private static async Task<bool> CleanUpAsync(IKeptEventTransaction transaction, IReadOnlyList<ExpiredEvent> found, CancellationToken token)
    {
        // With the keys locked no workflow begins to wait for these events, so look again who does.
        await transaction.LockEventKeysAsync([.. found.Select(row => row.Key)], token);
        var now = await transaction.ReadClockAsync(token);
        var expired = await transaction.ReadExpiredEventsAsync(now, [.. found.Select(row => row.Ordinal)], CleanupPage, token);
        if (expired.Count == 0) return false;
        foreach (var tenant in expired.Where(row => row.KeptUntil is not null).GroupBy(row => row.Tenant).OrderBy(tenant => tenant.Key, StringComparer.Ordinal))
            await transaction.RaiseEventHorizonAsync(tenant.Key, tenant.Max(row => row.KeptUntil!.Value), token);

        // Events with many deliveries take several steps. They stay until the last delivery is forgotten, or it could be made again.
        if (!await transaction.ForgetDeliveriesAsync([.. expired.Select(row => row.Occurrence)], DeliveryPage, token)) return true;
        var receipts = expired.Where(row => row.ReceiptUntil >= now).ToArray();
        if (receipts.Length > 0) await transaction.ReduceToReceiptsAsync(receipts, token);
        var deleted = expired.Except(receipts).ToArray();
        if (deleted.Length > 0) await transaction.DeleteEventsAsync(deleted, token);
        return true;
    }
}
