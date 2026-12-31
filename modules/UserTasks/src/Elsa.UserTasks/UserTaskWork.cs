using Elsa.UserTasks.Durability;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

internal sealed record UserTaskSignal(string TaskId, string? CompletionId);

internal static class UserTaskWork
{
    internal const string Prefix = "user-task";
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan KeepAnswerFor = TimeSpan.FromMinutes(1);

    internal static readonly DurableOperation<UserTaskCreation, bool> Open =
        new("user-task.open", AttemptTimeout, UserTaskJournalProtocol.IsTemporarilyUnavailable);
    internal static readonly DurableOperation<UserTaskSignal, UserTaskResponse?> Settle =
        new("user-task.settle", AttemptTimeout, UserTaskJournalProtocol.IsTemporarilyUnavailable);

    internal static readonly Activities.JobType<UserTaskSignal, Activities.ActivityUnit> Close = new("user-task.close");

    internal static readonly DurableBookmark<UserTaskCreation, UserTaskSignal, UserTaskResponse> Bookmark =
        new(Open, Settle, Close, TimeSpan.FromSeconds(5), KeepAnswerFor,
            id => $"{Prefix}:{id}", (id, completionId) => new(id, completionId),
            (signal, id) => signal.TaskId == id ? signal.CompletionId : null,
            (answer, id, completionId) => answer.TaskId == id && answer.CompletionId == completionId);

    internal static string Identity(string runId, string effectKey) =>
        "t" + Elsa.Serialization.Core.JsonHashInput.Hash(new[] { Prefix, runId, effectKey })[1..];
}

internal sealed class OpenUserTaskHandler(ModuleUserTaskRuntime runtime, TimeProvider clock) : Activities.IJobHandler<UserTaskCreation, OperationResult<bool>>
{
    public ValueTask<OperationResult<bool>> RunAsync(UserTaskCreation request, Activities.JobContext context, CancellationToken token) =>
        UserTaskWork.Open.RunAsync(attempt => runtime.OpenAsync(context, request, attempt), clock, token);
}

internal sealed class SettleUserTaskHandler(ModuleUserTaskRuntime runtime, TimeProvider clock)
    : Activities.IJobHandler<UserTaskSignal, OperationResult<UserTaskResponse?>>
{
    public ValueTask<OperationResult<UserTaskResponse?>> RunAsync(UserTaskSignal signal, Activities.JobContext context, CancellationToken token) =>
        UserTaskWork.Settle.RunAsync(attempt => runtime.SettleAsync(context, signal, attempt), clock, token);
}

internal sealed class CloseUserTaskHandler(ModuleUserTaskRuntime runtime) : Activities.IJobHandler<UserTaskSignal, Activities.ActivityUnit>
{
    public async ValueTask<Activities.ActivityUnit> RunAsync(UserTaskSignal signal, Activities.JobContext context, CancellationToken token)
    {
        await runtime.CloseAsync(context.RunId, signal.TaskId, token);
        return default;
    }
}
