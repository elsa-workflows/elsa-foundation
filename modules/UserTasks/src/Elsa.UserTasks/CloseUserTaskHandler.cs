using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

/// <summary>Closes the task of a cancelled activity at once, instead of at the relay's next scan.</summary>
internal sealed class CloseUserTaskHandler(UserTaskJournals journals, UserTaskReconciler reconciler)
    : Activities.IJobHandler<UserTaskSignal, Activities.ActivityUnit>
{
    public async ValueTask<Activities.ActivityUnit> RunAsync(UserTaskSignal signal, Activities.JobContext context, CancellationToken cancellationToken)
    {
        await using var scope = await journals.CreateScopeAsync();
        var journal = UserTaskJournals.Get(scope);
        if (await journal.FindAsync(journals.TenantId, signal.TaskId, cancellationToken) is { } task && task.WorkflowExecutionId == context.RunId)
            await reconciler.ReconcileAsync(journal, task, cancellationToken);
        return default;
    }
}
