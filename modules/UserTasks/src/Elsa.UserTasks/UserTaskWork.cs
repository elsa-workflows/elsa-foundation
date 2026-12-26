using Elsa.UserTasks.Durability;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

internal sealed record UserTaskSignal(string TaskId, string? CompletionId);

internal static class UserTaskWork
{
    internal const string Prefix = "user-task";
    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(1);

    internal static readonly DurableOperation<UserTaskCreation, bool> Open =
        new("user-task.open", JobTimeout, UserTaskJournalProtocol.IsTemporarilyUnavailable);
    internal static readonly DurableOperation<UserTaskSignal, UserTaskResponse?> Settle =
        new("user-task.settle", JobTimeout, UserTaskJournalProtocol.IsTemporarilyUnavailable);

    internal static readonly Activities.JobType<UserTaskSignal, Activities.ActivityUnit> Close = new("user-task.close");

    internal static readonly DurableBookmark<UserTaskCreation, UserTaskSignal, UserTaskResponse> Bookmark =
        new(Open, Settle, Close, TimeSpan.FromSeconds(5), JobTimeout,
            id => $"{Prefix}:{id}", (id, completionId) => new(id, completionId),
            (signal, id) => signal.TaskId == id ? signal.CompletionId : null,
            (answer, id, completionId) => answer.TaskId == id && answer.CompletionId == completionId);

    internal static string Identity(string runId, string effectKey) =>
        "t" + Elsa.Serialization.Core.JsonHashInput.Hash(new[] { Prefix, runId, effectKey })[1..];
}

internal sealed class OpenUserTaskHandler(ModuleUserTaskRuntime runtime) : Activities.IJobHandler<UserTaskCreation, OperationResult<bool>>
{
    public ValueTask<OperationResult<bool>> RunAsync(UserTaskCreation request, Activities.JobContext context, CancellationToken token) =>
        UserTaskWork.Open.RunAsync(() => runtime.OpenAsync(context, request, token), token);
}

internal sealed class SettleUserTaskHandler(ModuleUserTaskRuntime runtime)
    : Activities.IJobHandler<UserTaskSignal, OperationResult<UserTaskResponse?>>
{
    public ValueTask<OperationResult<UserTaskResponse?>> RunAsync(UserTaskSignal signal, Activities.JobContext context, CancellationToken token) =>
        UserTaskWork.Settle.RunAsync(() => runtime.SettleAsync(context, signal, token), token);
}

internal sealed class CloseUserTaskHandler(ModuleUserTaskRuntime runtime) : Activities.IJobHandler<UserTaskSignal, Activities.ActivityUnit>
{
    public async ValueTask<Activities.ActivityUnit> RunAsync(UserTaskSignal signal, Activities.JobContext context, CancellationToken token)
    {
        await runtime.CloseAsync(context.RunId, signal.TaskId, token);
        return default;
    }
}
