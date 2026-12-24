extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Serialization.Core;
using Elsa.UserTasks.Durability;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.UserTasks;

internal sealed record UserTaskSignal(string TaskId, string? CompletionId);

internal static class UserTaskWork
{
    internal const string Prefix = "user-task";
    internal const string CloseName = "user-task.close";
    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(1);

    internal static readonly DurableOperation<UserTaskCreation, bool> Open =
        new("user-task.open", JobTimeout, UserTaskJournalProtocol.IsTemporarilyUnavailable);
    internal static readonly DurableOperation<UserTaskSignal, UserTaskResponse?> Settle =
        new("user-task.settle", JobTimeout, UserTaskJournalProtocol.IsTemporarilyUnavailable);

    internal static readonly DurableBookmark<UserTaskCreation, UserTaskSignal, UserTaskResponse> Bookmark =
        new(Open, Settle, CloseName, TimeSpan.FromSeconds(5), JobTimeout,
            id => $"{Prefix}:{id}", (id, completionId) => new(id, completionId),
            (signal, id) => signal.TaskId == id ? signal.CompletionId : null,
            (answer, id, completionId) => answer.TaskId == id && answer.CompletionId == completionId);

    internal static string Identity(string runId, string effectKey) =>
        "t" + Elsa.Serialization.Core.JsonHashInput.Hash(new[] { Prefix, runId, effectKey })[1..];
}

internal sealed class OpenUserTaskWork(ModuleUserTaskRuntime runtime) : Contracts.IActivityWork
{
    public string Name => UserTaskWork.Open.Name;

    public ValueTask<JsonElement?> RunAsync(Contracts.ActivityWorkContext context, CancellationToken token) =>
        UserTaskWork.Open.RunAsync(context, token, runtime.OpenAsync);
}

internal sealed class SettleUserTaskWork(ModuleUserTaskRuntime runtime) : Contracts.IActivityWork
{
    public string Name => UserTaskWork.Settle.Name;

    public ValueTask<JsonElement?> RunAsync(Contracts.ActivityWorkContext context, CancellationToken token) =>
        UserTaskWork.Settle.RunAsync(context, token, runtime.SettleAsync);
}

internal sealed class CloseUserTaskWork(ModuleUserTaskRuntime runtime) : Contracts.IActivityWork
{
    public string Name => UserTaskWork.CloseName;

    public async ValueTask<JsonElement?> RunAsync(Contracts.ActivityWorkContext context, CancellationToken token)
    {
        if (context.Arguments?.Deserialize<UserTaskSignal>(JsonBaseline.Options) is { } request)
            await runtime.CloseAsync(context.RunId, request.TaskId, token);
        return null;
    }
}
