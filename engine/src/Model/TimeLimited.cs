namespace Elsa.Workflows.Engine.Model;

internal static class TimeLimited
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    /// <summary>
    /// Runs the code of a job. Returns its ended task, or null when <paramref name="limit"/> passed first. The code is then told that
    /// its time is up, and nothing waits for it.
    /// </summary>
    internal static async Task<Task<T>?> RunAsync<T>(Func<CancellationToken, Task<T>> run, TimeSpan limit, CancellationToken cancellationToken)
    {
        var running = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var work = Task.Run(() => run(running.Token), CancellationToken.None);
        await ((Task)work).WaitAsync(limit < LongestWait ? limit : LongestWait).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (work.IsCompleted)
        {
            running.Dispose();
            return work;
        }

        // The source stays undisposed, or the code would not hear of it.
        _ = running.CancelAsync();
        return null;
    }
}
