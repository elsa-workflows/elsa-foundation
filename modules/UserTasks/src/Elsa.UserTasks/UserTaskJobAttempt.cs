using Elsa.Workflows.Runtime.Core.UserTasks;

namespace Elsa.UserTasks;

/// <summary>Gives a journal operation one minute, and asks for a retry when the journal is away or doesn't answer.</summary>
internal static class UserTaskJobAttempt
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    internal static async ValueTask<UserTaskJobResult<T>> RunAsync<T>(Func<CancellationToken, ValueTask<T>> execute, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var work = Task.Run(() => execute(attempt.Token).AsTask(), CancellationToken.None);
        try { return new(await work.WaitAsync(Timeout, clock)); }
        catch (Exception error) when (UserTaskJournalProtocol.IsTemporarilyUnavailable(error, cancellationToken))
        {
            return new(default, Retry: true);
        }
        finally
        {
            // Not every database driver ends at its cancellation, and some block the thread that cancels, so nothing waits for either.
            if (work.IsCompleted) attempt.Dispose();
            else _ = attempt.CancelAsync();
        }
    }

    /// <summary>Asks for a retry, because a parked workflow can't take part in its task yet.</summary>
    internal static UserTaskException Parked() =>
        new("unavailable", "The owning workflow is parked. Its task remains pending recovery.");
}
