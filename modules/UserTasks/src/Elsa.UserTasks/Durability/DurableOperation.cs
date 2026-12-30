using System.Text.Json;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks.Durability;

// The activity schedules the operation again when the journal was away, for as long as its task is open.
internal sealed record OperationResult<T>(T? Value, bool Retry = false);

internal sealed class DurableOperation<TRequest, TResult>(string name, TimeSpan attemptTimeout,
    Func<Exception, CancellationToken, bool> isTransient) where TRequest : class
{
    // It counts while no host runs too, and the workflow fails when it passes. An attempt gives up much sooner, and the activity asks again.
    private static readonly TimeSpan LongestWait = TimeSpan.FromDays(365);

    internal Activities.JobType<TRequest, OperationResult<TResult>> Job { get; } = new(name);

    internal Activities.Wait Schedule(TRequest request, bool opensTrackedWait = false) =>
        Activities.Wait.ForJob(Job, request, LongestWait, opensTrackedWait);

    internal OperationResult<TResult>? Read(JsonElement? payload) => Job.ReadResult(payload);

    internal async ValueTask<OperationResult<TResult>> RunAsync(Func<CancellationToken, ValueTask<TResult>> execute, TimeProvider clock, CancellationToken token)
    {
        using var timeout = new CancellationTokenSource(attemptTimeout, clock);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
        try { return new(await execute(attempt.Token)); }
        catch (Exception error) when (isTransient(error, token)) { return new(default, Retry: true); }
    }
}
