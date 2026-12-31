using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Microsoft.Extensions.DependencyInjection;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

/// <summary>Gives background work a scope of its own on the journal, and tells which tasks in it belong to this module.</summary>
internal sealed class UserTaskJournals(IServiceScopeFactory scopes, PersistenceScope persistence)
{
    internal string TenantId => persistence.Value;

    internal ValueTask<AsyncServiceScope> CreateScopeAsync() => scopes.CreateAsyncScopeAsync(persistence);

    internal static IActorUserTaskJournal Get(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IUserTaskStore>() is IActorUserTaskJournal { IsDurable: true } journal
            ? journal
            : throw new InvalidOperationException("User Tasks require the selected durable task journal.");

    internal bool Owns(UserTaskRecord task) => task.TenantId == TenantId &&
        task.ActorRecipient is { } recipient && recipient.ActorId == task.WorkflowExecutionId &&
        recipient.FrameId == task.InvocationId && recipient.FrameId == task.Id &&
        !string.IsNullOrWhiteSpace(recipient.WaitId) && task.OperationKey == task.Id;

    /// <summary>Whether the job was started by the activity that is waiting for this task.</summary>
    internal bool Matches(UserTaskRecord task, Activities.JobContext context) => Owns(task) &&
        task.WorkflowExecutionId == context.RunId && task.ExecutableNodeId == context.ActivityId &&
        task.ActorRecipient!.WaitId == context.WaitId;
}
