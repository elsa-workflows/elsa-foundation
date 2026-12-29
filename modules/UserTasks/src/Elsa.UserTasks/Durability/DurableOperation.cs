using System.Text.Json;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks.Durability;

// The activity schedules the operation again when the journal was away, for as long as its task is open.
internal sealed record OperationResult<T>(T? Value, bool Retry = false);

internal sealed class DurableOperation<TRequest, TResult>(string name, TimeSpan timeout,
    Func<Exception, CancellationToken, bool> isTransient) where TRequest : class
{
    internal Activities.JobType<TRequest, OperationResult<TResult>> Job { get; } = new(name);

    internal Activities.Wait Schedule(TRequest request, bool opensTrackedWait = false) =>
        Activities.Wait.ForJob(Job, request, timeout, opensTrackedWait);

    internal OperationResult<TResult>? Read(JsonElement? payload) => Job.ReadResult(payload);

    internal async ValueTask<OperationResult<TResult>> RunAsync(Func<ValueTask<TResult>> execute, CancellationToken token)
    {
        try { return new(await execute()); }
        catch (Exception error) when (isTransient(error, token)) { return new(default, Retry: true); }
    }
}
