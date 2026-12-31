using Elsa.Workflows.Runtime.Core.UserTasks;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

/// <summary>Gives the activity the accepted answer, once it is certain that this answer resumed it.</summary>
internal sealed class SettleUserTaskHandler(UserTaskJournals journals, Activities.IWorkflowWaits waits, TimeProvider clock)
    : Activities.IJobHandler<UserTaskSignal, UserTaskJobResult<UserTaskResponse?>>
{
    public ValueTask<UserTaskJobResult<UserTaskResponse?>> RunAsync(UserTaskSignal signal, Activities.JobContext context, CancellationToken cancellationToken) =>
        UserTaskJobAttempt.RunAsync(token => SettleAsync(signal, context, token), clock, cancellationToken);

    private async ValueTask<UserTaskResponse?> SettleAsync(UserTaskSignal signal, Activities.JobContext context, CancellationToken cancellationToken)
    {
        if (context.WaitId is not { Length: > 0 }) return null;
        await using var scope = await journals.CreateScopeAsync();
        var task = await UserTaskJournals.Get(scope).FindAsync(journals.TenantId, signal.TaskId, cancellationToken);
        if (task is null || !journals.Matches(task, context) ||
            task.Status is not (UserTaskStatus.CompletionPending or UserTaskStatus.Completed) ||
            task.Decision?.Response is not { } response || response.CompletionId != signal.CompletionId)
            return null;
        // A Completed journal row was written only after the exact event receipt was observed.
        // Its module acknowledgement may already have cleared that receipt before this work runs.
        if (task.Status == UserTaskStatus.Completed) return response;
        var proof = await waits.FindAsync(context.RunId, context.WaitId, cancellationToken);
        if (proof.State == Activities.WaitState.Parked) throw UserTaskJobAttempt.Parked();
        return proof is { State: Activities.WaitState.Resumed } && proof.EventId == signal.CompletionId ? response : null;
    }
}
