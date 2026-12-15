extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Workflows.Runtime.UserTasks;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.UserTasks;

internal sealed record UserTaskSignal(string TaskId, string? CompletionId);
internal sealed record UserTaskWorkResult<T>(T? Value, bool Retry = false);

internal static class UserTaskWork
{
    internal const string Prefix = "user-task";
    internal const string OpenName = "user-task.open";
    internal const string SettleName = "user-task.settle";
    internal const string CloseName = "user-task.close";
    internal static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Key(string taskId) => $"{Prefix}:{taskId}";

    internal static string Identity(string runId, string effectKey) =>
        "t" + Elsa.Workflows.Runtime.UserTasks.UserTaskRules.Id(Prefix, runId, effectKey)[1..];

    internal static UserTaskWorkResult<T>? ReadResult<T>(JsonElement? payload) =>
        payload?.Deserialize<UserTaskWorkResult<T>>(Json);

    internal static async ValueTask<JsonElement?> RunAsync<T>(Func<ValueTask<T>> invoke, CancellationToken token)
    {
        UserTaskWorkResult<T> result;
        try
        {
            result = new(await invoke());
        }
        catch (Exception error) when (UserTaskAvailability.IsUnavailable(error, token))
        {
            result = new(default, Retry: true);
        }
        return JsonSerializer.SerializeToElement(result, Json);
    }
}

internal sealed class OpenUserTaskWork(ModuleUserTaskRuntime runtime) : Contracts.IActivityWork
{
    public string Name => UserTaskWork.OpenName;

    public ValueTask<JsonElement?> RunAsync(Contracts.ActivityWorkContext context, CancellationToken token) =>
        UserTaskWork.RunAsync(async () =>
        {
            var request = context.Arguments?.Deserialize<Elsa.Workflows.Runtime.Core.UserTasks.UserTaskCreation>(UserTaskWork.Json);
            return request is not null && await runtime.OpenAsync(context, request, token);
        }, token);
}

internal sealed class SettleUserTaskWork(ModuleUserTaskRuntime runtime) : Contracts.IActivityWork
{
    public string Name => UserTaskWork.SettleName;

    public ValueTask<JsonElement?> RunAsync(Contracts.ActivityWorkContext context, CancellationToken token) =>
        UserTaskWork.RunAsync(async () =>
        {
            var request = context.Arguments?.Deserialize<UserTaskSignal>(UserTaskWork.Json);
            return request is null ? null : await runtime.SettleAsync(context, request, token);
        }, token);
}

internal sealed class CloseUserTaskWork(ModuleUserTaskRuntime runtime) : Contracts.IActivityWork
{
    public string Name => UserTaskWork.CloseName;

    public async ValueTask<JsonElement?> RunAsync(Contracts.ActivityWorkContext context, CancellationToken token)
    {
        if (context.Arguments?.Deserialize<UserTaskSignal>(UserTaskWork.Json) is { } request)
            await runtime.CloseAsync(context.RunId, request.TaskId, token);
        return null;
    }
}
