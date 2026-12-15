extern alias ActivityContracts;

using System.Text.Json;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.UserTasks;

internal sealed record UserTaskSignal(string TaskId, string? CompletionId);
internal sealed record UserTaskOpened(bool Opened);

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

    internal static (T? Value, bool Retry) ReadResult<T>(JsonElement? payload)
    {
        if (payload?.Deserialize<JobResult>(Json) is not { Error: null, Result: { } result }) return (default, true);
        return (JsonSerializer.Deserialize<T>(result, Json), false);
    }

    private sealed record JobResult(string? Result, string? Error);
}

internal sealed class OpenUserTaskWork(ModuleUserTaskRuntime runtime) : Contracts.IActivityWork
{
    public string Name => UserTaskWork.OpenName;

    public async ValueTask<JsonElement?> RunAsync(Contracts.ActivityWorkContext context, CancellationToken token)
    {
        var request = context.Arguments?.Deserialize<Elsa.Workflows.Runtime.Core.UserTasks.UserTaskCreation>(UserTaskWork.Json);
        var opened = request is not null && await runtime.OpenAsync(context, request, token);
        return JsonSerializer.SerializeToElement(new UserTaskOpened(opened), UserTaskWork.Json);
    }
}

internal sealed class SettleUserTaskWork(ModuleUserTaskRuntime runtime) : Contracts.IActivityWork
{
    public string Name => UserTaskWork.SettleName;

    public async ValueTask<JsonElement?> RunAsync(Contracts.ActivityWorkContext context, CancellationToken token)
    {
        var request = context.Arguments?.Deserialize<UserTaskSignal>(UserTaskWork.Json);
        var result = request is null ? null : await runtime.SettleAsync(context, request, token);
        return JsonSerializer.SerializeToElement(result, UserTaskWork.Json);
    }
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
