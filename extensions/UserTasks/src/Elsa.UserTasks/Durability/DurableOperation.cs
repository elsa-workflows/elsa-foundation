extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Serialization.Core;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.UserTasks.Durability;

// Keep the existing web JSON envelope and stable work name across owner restarts.
internal sealed record OperationResult<T>(T? Value, bool Retry = false);

internal sealed class DurableOperation<TRequest, TResult>(string name, TimeSpan timeout,
    Func<Exception, CancellationToken, bool> isTransient) where TRequest : class
{
    internal string Name => name;

    internal Contracts.Wait Schedule(TRequest request, bool opensTrackedWait = false) =>
        Contracts.Wait.ForWork(name, JsonSerializer.SerializeToElement(request, JsonBaseline.Options), timeout, opensTrackedWait);

    internal OperationResult<TResult>? Read(JsonElement? payload) =>
        payload?.Deserialize<OperationResult<TResult>>(JsonBaseline.Options);

    internal async ValueTask<JsonElement?> RunAsync(Contracts.ActivityWorkContext context, CancellationToken token,
        Func<Contracts.ActivityWorkContext, TRequest, CancellationToken, ValueTask<TResult>> execute)
    {
        OperationResult<TResult> result;
        try
        {
            var request = context.Arguments?.Deserialize<TRequest>(JsonBaseline.Options);
            result = new(request is null ? default : await execute(context, request, token));
        }
        catch (Exception error) when (isTransient(error, token))
        {
            result = new(default, Retry: true);
        }
        return JsonSerializer.SerializeToElement(result, JsonBaseline.Options);
    }
}
