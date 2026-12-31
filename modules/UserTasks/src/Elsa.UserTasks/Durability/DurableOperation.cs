using System.Text.Json;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks.Durability;

// The activity schedules the operation again when the journal was away, for as long as its task is open.
internal sealed record OperationResult<T>(T? Value, bool Retry = false);

internal sealed class DurableOperation<TRequest, TResult>(string name, TimeSpan attemptTimeout,
    Func<Exception, CancellationToken, bool> isTransient) where TRequest : class
{
    // This deadline also runs while no host does, and the workflow fails when it passes. An attempt ends much sooner, and the activity asks again.
    private static readonly TimeSpan LongestWait = TimeSpan.FromDays(365);

    internal Activities.JobType<TRequest, OperationResult<TResult>> Job { get; } = new(name);

    internal Activities.Wait Schedule(TRequest request, bool opensTrackedWait = false) =>
        Activities.Wait.ForJob(Job, request, LongestWait, opensTrackedWait);

    internal OperationResult<TResult>? Read(JsonElement? payload) => Job.ReadResult(payload);

    internal async ValueTask<OperationResult<TResult>> RunAsync(Func<CancellationToken, ValueTask<TResult>> execute, TimeProvider clock, CancellationToken token)
    {
        var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        var work = Task.Run(() => execute(attempt.Token).AsTask(), CancellationToken.None);
        try { return new(await work.WaitAsync(attemptTimeout, clock)); }
        catch (Exception error) when (isTransient(error, token)) { return new(default, Retry: true); }
        finally
        {
            // Not every database driver ends at its cancellation, and some block the thread that cancels, so nothing waits for either.
            if (work.IsCompleted) attempt.Dispose();
            else _ = attempt.CancelAsync();
        }
    }
}
