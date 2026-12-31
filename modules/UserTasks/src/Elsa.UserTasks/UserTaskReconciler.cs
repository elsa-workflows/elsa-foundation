using System.Text.Json;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

/// <summary>
/// Brings a task in the journal in line with the workflow that waits for it: delivers an accepted answer, completes the task when the
/// workflow took it, and cancels the task when the workflow no longer waits.
/// </summary>
internal sealed class UserTaskReconciler(UserTaskJournals journals, Activities.IWorkflowWaits waits, Activities.IWorkflowEvents events,
    TimeProvider clock) : IActorUserTaskRuntime
{
    private static readonly TimeSpan KeepAnswerFor = TimeSpan.FromMinutes(1);

    public bool Owns(UserTaskRecord task) => journals.Owns(task);

    public async ValueTask ReconcileAsync(UserTaskRecord task, CancellationToken cancellationToken = default)
    {
        if (!NeedsWork(task)) return;
        await using var scope = await journals.CreateScopeAsync();
        var journal = UserTaskJournals.Get(scope);
        if (await journal.FindAsync(journals.TenantId, task.Id, cancellationToken) is { } latest)
            await ReconcileAsync(journal, latest, cancellationToken);
    }

    internal async ValueTask ReconcileAsync(IActorUserTaskJournal journal, UserTaskRecord task, CancellationToken cancellationToken)
    {
        if (!NeedsWork(task)) return;
        var owner = task.ActorRecipient!;
        var wait = await waits.FindAsync(owner.ActorId, owner.WaitId, cancellationToken);
        var completionId = task.Status is UserTaskStatus.Completed or UserTaskStatus.CompletionPending
            ? task.Decision?.Response.CompletionId : null;

        if (task.Status == UserTaskStatus.Completed)
        {
            if (completionId is not null) await AcknowledgeAsync(journal, task, owner, wait, completionId, cancellationToken);
        }
        // Whole-run termination can remove a wait without calling the activity's cancellation hook.
        else if (wait.State == Activities.WaitState.Gone)
            await TransitionAsync(journal, task, UserTaskStatus.Cancelled, "cancelled", "workflow", cancellationToken);
        else if (completionId is null) return;
        else if (wait.State == Activities.WaitState.Resumed && wait.EventId == completionId)
            await TransitionAsync(journal, task, UserTaskStatus.Completed, "completed", task.Decision!.ActorId, cancellationToken);
        else if (wait.State == Activities.WaitState.Live)
            await events.PublishAsync(UserTaskKeys.Answer(task.Id),
                JsonSerializer.SerializeToElement(new UserTaskSignal(task.Id, completionId), JsonBaseline.Options),
                new(completionId, KeepFor: KeepAnswerFor), cancellationToken);
    }

    // The engine may forget the answer only now that the journal has the completion, even if the workflow has already ended.
    private async ValueTask AcknowledgeAsync(IActorUserTaskJournal journal, UserTaskRecord task, UserTaskActorRecipient owner,
        Activities.WaitStatus wait, string completionId, CancellationToken cancellationToken)
    {
        if (wait.State == Activities.WaitState.Resumed && wait.EventId == completionId)
        {
            await waits.AcknowledgeAsync(owner.ActorId, owner.WaitId, completionId, cancellationToken);
            wait = await waits.FindAsync(owner.ActorId, owner.WaitId, cancellationToken);
        }
        if (wait.State == Activities.WaitState.Gone && task.Acknowledge(completionId) is { } acknowledged)
            await journal.TryWriteAsync(acknowledged, task.Revision, cancellationToken);
    }

    private async ValueTask TransitionAsync(IActorUserTaskJournal journal, UserTaskRecord task, UserTaskStatus status,
        string operation, string author, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        // Another host can have changed the task first. The next scan then sees that change.
        await journal.TryWriteAsync(task with
        {
            Status = status, Revision = task.Revision + 1, UpdatedAt = now,
            History = [.. task.History, new(operation, author, now, task.Decision?.Response.Action, task.AssigneeId, task.GroupId)]
        }, task.Revision, cancellationToken);
    }

    private bool NeedsWork(UserTaskRecord task) => Owns(task) &&
        task is not ({ Status: UserTaskStatus.Cancelled } or { Status: UserTaskStatus.Completed, ActorAcknowledged: true });
}
