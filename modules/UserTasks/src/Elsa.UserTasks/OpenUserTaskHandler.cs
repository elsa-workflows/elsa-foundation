using Elsa.Workflows.Runtime.Core.UserTasks;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

/// <summary>Writes a task to the journal, once for each workflow step.</summary>
internal sealed class OpenUserTaskHandler(UserTaskJournals journals, Activities.IWorkflowWaits waits, TimeProvider clock)
    : Activities.IJobHandler<UserTaskCreation, UserTaskJobResult<bool>>
{
    public ValueTask<UserTaskJobResult<bool>> RunAsync(UserTaskCreation request, Activities.JobContext context, CancellationToken cancellationToken) =>
        UserTaskJobAttempt.RunAsync(token => OpenAsync(request, context, token), clock, cancellationToken);

    private async ValueTask<bool> OpenAsync(UserTaskCreation request, Activities.JobContext context, CancellationToken cancellationToken)
    {
        if (context.WaitId is not { Length: > 0 } waitId || context.RunId != request.WorkflowExecutionId ||
            context.ActivityId != request.ExecutableNodeId || request.OperationKey != request.InvocationId)
            return false;
        var opening = await waits.FindAsync(context.RunId, waitId, cancellationToken);
        if (opening.State == Activities.WaitState.Parked) throw UserTaskJobAttempt.Parked();
        if (opening.State != Activities.WaitState.Opening) return false;

        await using var scope = await journals.CreateScopeAsync();
        var journal = UserTaskJournals.Get(scope);
        if (await FindAsync() is { } prior) return journals.Matches(prior, context);

        var creation = request with
        {
            AssigneeId = string.IsNullOrWhiteSpace(request.AssigneeId) ? null : request.AssigneeId,
            GroupId = string.IsNullOrWhiteSpace(request.GroupId) ? null : request.GroupId
        };
        UserTaskForm? form;
        try
        {
            form = await UserTaskCreationRules.ValidateAsync(creation, journals.TenantId, journal, scope.ServiceProvider, cancellationToken);
        }
        catch (UserTaskException error) when (error.Code == "validation")
        {
            // Another attempt can have opened the task before its form or assignee went away.
            return await FindAsync() is { } replay && journals.Matches(replay, context);
        }

        if (await journal.TryWriteAsync(NewTask(creation, form, waitId), null, cancellationToken)) return true;
        return await FindAsync() is { } opened && journals.Matches(opened, context);

        ValueTask<UserTaskRecord?> FindAsync() => journal.FindAsync(journals.TenantId, request.OperationKey, cancellationToken);
    }

    private UserTaskRecord NewTask(UserTaskCreation creation, UserTaskForm? form, string waitId)
    {
        var now = clock.GetUtcNow();
        return new(creation.OperationKey, journals.TenantId, creation.WorkflowExecutionId, creation.InvocationId,
            creation.ExecutableNodeId, creation.OperationKey, creation.Title, creation.Description, creation.AssigneeId, creation.GroupId,
            null, creation.Actions.ToArray(), creation.OptionalFormActions.ToArray(), form, creation.Prefill, UserTaskStatus.Open, 1, now, now,
            [new("created", "workflow", now, AssigneeId: creation.AssigneeId, GroupId: creation.GroupId)])
        {
            ActorRecipient = new(creation.WorkflowExecutionId, creation.InvocationId, waitId)
        };
    }
}
