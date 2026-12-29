namespace Elsa.Workflows.Engine.Durable;

internal static class StoreCallCancellation
{
    /// <summary>
    /// Cancels store calls from a thread of its own. Npgsql blocks the thread that cancels a call for as long as the server is silent, so the
    /// calls of a busy host would use up the thread pool.
    /// </summary>
    internal static void Start(CancellationTokenSource calls) => _ = Task.Factory.StartNew(() =>
    {
        // The call can have ended meanwhile, and a driver can throw. Whoever cancels a call doesn't count on it.
        try { calls.Cancel(); }
        catch (Exception) { }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
