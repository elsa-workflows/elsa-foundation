namespace Elsa.Workflows.Engine.Durable;

/// <summary>Deletes expired rows for as long as a node runs. Every node of a cluster may run it.</summary>
internal static class ExpiredRowSweep
{
    /// <summary>The most rows one <see cref="IWorkerStore.SweepAsync"/> deletes from a table: its transaction stays short on a large backlog.</summary>
    internal const int Batch = 1_000;

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan BetweenBatches = TimeSpan.FromMilliseconds(50);

    internal static async Task RunAsync(IWorkerStore store, Action<Exception> report, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                var removed = 0;
                try { removed = await store.SweepAsync(stop); }
                catch (Exception error) when (!stop.IsCancellationRequested) { report(error); }
                await Task.Delay(removed >= Batch ? BetweenBatches : Interval, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}
