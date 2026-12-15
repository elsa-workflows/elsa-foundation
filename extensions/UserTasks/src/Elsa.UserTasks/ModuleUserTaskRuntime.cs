extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.UserTasks;

internal sealed class ModuleUserTaskRuntime(IServiceScopeFactory scopes, PersistenceScope persistence,
    Contracts.IWorkflowWaits waits, Contracts.IWorkflowEvents events, TimeProvider clock, ILogger<ModuleUserTaskRuntime> logger)
    : IActorUserTaskRuntime
{
    private const int PageSize = 25;
    private static readonly TimeSpan ScanDelay = TimeSpan.FromSeconds(1);

    internal async Task RequireJournalAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var scope = await scopes.CreateAsyncScopeAsync(persistence);
        _ = Journal(scope.ServiceProvider);
        _ = scope.ServiceProvider.GetRequiredService<IUserTaskAccess>();
    }

    public bool Owns(UserTaskRecord task) => task.TenantId == persistence.Value &&
        task.ActorRecipient is { } recipient && recipient.ActorId == task.WorkflowExecutionId &&
        recipient.FrameId == task.InvocationId && recipient.FrameId == task.Id &&
        !string.IsNullOrWhiteSpace(recipient.WaitId) && task.OperationKey == task.Id && task.Recipient is null;

    internal async ValueTask<bool> OpenAsync(Contracts.ActivityWorkContext context, UserTaskCreation request, CancellationToken token)
    {
        if (context.WaitId is not { Length: > 0 } waitId || context.RunId != request.WorkflowExecutionId ||
            context.ActivityId != request.ExecutableNodeId || request.OperationKey != request.InvocationId)
            return false;
        var opening = await waits.FindAsync(context.RunId, waitId, token);
        if (opening.State == Contracts.WaitState.Parked)
            throw new UserTaskException("unavailable", "The owning workflow is parked. Its task remains pending recovery.");
        if (opening.State != Contracts.WaitState.Opening) return false;

        var tenantId = persistence.Value;
        var creation = request with
        {
            AssigneeId = string.IsNullOrWhiteSpace(request.AssigneeId) ? null : request.AssigneeId,
            GroupId = string.IsNullOrWhiteSpace(request.GroupId) ? null : request.GroupId
        };
        await using var scope = await scopes.CreateAsyncScopeAsync(persistence);
        var services = scope.ServiceProvider;
        var journal = Journal(services);
        if (await journal.FindAsync(tenantId, creation.OperationKey, token) is { } prior)
            return Matches(prior, context);
        UserTaskForm? form;
        try
        {
            form = await ResolveFormAsync(journal, services, tenantId, creation, token);
        }
        catch (UserTaskException error) when (error.Code == "validation")
        {
            if (await journal.FindAsync(tenantId, creation.OperationKey, token) is { } replay)
                return Matches(replay, context);
            return false;
        }

        var now = clock.GetUtcNow();
        var task = new UserTaskRecord(creation.OperationKey, tenantId, context.RunId, creation.InvocationId, context.ActivityId, creation.OperationKey,
            creation.Title, creation.Description, creation.AssigneeId, creation.GroupId, null, creation.Actions.ToArray(),
            creation.OptionalFormActions.ToArray(), form, creation.Prefill, UserTaskStatus.Open, 1, now, now,
            [new("created", "workflow", now, AssigneeId: creation.AssigneeId, GroupId: creation.GroupId)])
        {
            ActorRecipient = new(context.RunId, creation.InvocationId, context.WaitId!)
        };
        if (await journal.TryWriteAsync(task, null, token)) return true;
        return await journal.FindAsync(tenantId, task.Id, token) is { } opened && Matches(opened, context);
    }

    internal async ValueTask<UserTaskResponse?> SettleAsync(Contracts.ActivityWorkContext context, UserTaskSignal signal, CancellationToken token)
    {
        if (context.WaitId is not { Length: > 0 }) return null;
        await using var scope = await scopes.CreateAsyncScopeAsync(persistence);
        var task = await Journal(scope.ServiceProvider).FindAsync(persistence.Value, signal.TaskId, token);
        if (task is null || !Matches(task, context) ||
            task.Status is not (UserTaskStatus.CompletionPending or UserTaskStatus.Completed) ||
            task.Decision?.Response is not { } response || response.CompletionId != signal.CompletionId)
            return null;
        // A Completed journal row was written only after the exact event receipt was observed.
        // Its module acknowledgement may already have cleared that receipt before this work runs.
        if (task.Status == UserTaskStatus.Completed) return response;
        var proof = await waits.FindAsync(context.RunId, context.WaitId, token);
        if (proof.State == Contracts.WaitState.Parked)
            throw new UserTaskException("unavailable", "The owning workflow is parked. Its task remains pending recovery.");
        return proof is { State: Contracts.WaitState.Resumed } && proof.EventId == signal.CompletionId ? response : null;
    }

    internal async ValueTask CloseAsync(string runId, string taskId, CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(persistence);
        var journal = Journal(scope.ServiceProvider);
        if (await journal.FindAsync(persistence.Value, taskId, token) is { } task && Owns(task) &&
            task.WorkflowExecutionId == runId && NeedsWork(task))
            await ReconcileAsync(journal, task, token);
    }

    public async ValueTask ReconcileAsync(UserTaskRecord task, CancellationToken cancellationToken = default)
    {
        if (!Owns(task) || !NeedsWork(task)) return;
        await using var scope = await scopes.CreateAsyncScopeAsync(persistence);
        var journal = Journal(scope.ServiceProvider);
        var latest = await journal.FindAsync(persistence.Value, task.Id, cancellationToken);
        if (latest is not null && Owns(latest) && NeedsWork(latest))
            await ReconcileAsync(journal, latest, cancellationToken);
    }

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        string? afterAccepted = null;
        string? afterOpen = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                afterAccepted = await ScanAsync(accepted: true, afterAccepted, cancellationToken);
                afterOpen = await ScanAsync(accepted: false, afterOpen, cancellationToken);
                await Task.Delay(ScanDelay, clock, cancellationToken);
            }
        }
        catch (OperationCanceledException error) when
            (cancellationToken.IsCancellationRequested && error.CancellationToken == cancellationToken) { }
    }

    private async Task<string?> ScanAsync(bool accepted, string? after, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = await scopes.CreateAsyncScopeAsync(persistence);
            var journal = Journal(scope.ServiceProvider);
            var page = await journal.RecoverOwnedAsync(persistence.Value, accepted, PageSize, after, cancellationToken);
            foreach (var task in page.Items)
            {
                try { await ReconcileAsync(journal, task, cancellationToken); }
                catch (Exception error) when (UserTaskJournalProtocol.IsTemporarilyUnavailable(error, cancellationToken))
                {
                    logger.LogDebug("User task {TaskId} remains queued for reconciliation.", task.Id);
                }
            }
            return page.Next;
        }
        catch (Exception error) when (UserTaskJournalProtocol.IsTemporarilyUnavailable(error, cancellationToken))
        {
            logger.LogWarning("User task reconciliation is temporarily unavailable. The journal will retry.");
            return after;
        }
    }

    private async ValueTask ReconcileAsync(IActorUserTaskJournal journal, UserTaskRecord task, CancellationToken token)
    {
        if (!Owns(task) || task.ActorRecipient is not { } owner || !NeedsWork(task)) return;
        var status = await waits.FindAsync(owner.ActorId, owner.WaitId, token);
        var accepted = task.Decision?.Response;
        if (task.Status == UserTaskStatus.Completed && accepted is not null)
        {
            if (status is { State: Contracts.WaitState.Resumed } && status.EventId == accepted.CompletionId)
            {
                await waits.AcknowledgeAsync(owner.ActorId, owner.WaitId, accepted.CompletionId, token);
                status = await waits.FindAsync(owner.ActorId, owner.WaitId, token);
            }
            if (status.State == Contracts.WaitState.Gone && task.Acknowledge(accepted.CompletionId) is { } acknowledged)
                await journal.TryWriteAsync(acknowledged, task.Revision, token);
            return;
        }

        if (task.Status == UserTaskStatus.CompletionPending && accepted is not null)
        {
            if (status is { State: Contracts.WaitState.Resumed } && status.EventId == accepted.CompletionId)
            {
                await TransitionAsync(journal, task, UserTaskStatus.Completed, "completed", token);
                return;
            }

            if (status.State == Contracts.WaitState.Live)
            {
                await events.PublishAsync(UserTaskWork.Key(task.Id),
                    JsonSerializer.SerializeToElement(new UserTaskSignal(task.Id, accepted.CompletionId), UserTaskWork.Json),
                    new(accepted.CompletionId, KeepFor: UserTaskWork.JobTimeout), token);
                return;
            }
        }

        if (status.State == Contracts.WaitState.Gone)
            await TransitionAsync(journal, task, UserTaskStatus.Cancelled, "cancelled", token);
    }

    private static bool NeedsWork(UserTaskRecord task) =>
        task.Status is not (UserTaskStatus.Completed or UserTaskStatus.Cancelled) || task is { Status: UserTaskStatus.Completed, ActorAcknowledged: false };

    private bool Matches(UserTaskRecord task, Contracts.ActivityWorkContext context) => Owns(task) &&
        task.WorkflowExecutionId == context.RunId && task.ExecutableNodeId == context.ActivityId &&
        task.ActorRecipient!.WaitId == context.WaitId;

    private ValueTask<bool> TransitionAsync(IUserTaskStore journal, UserTaskRecord current, UserTaskStatus status,
        string operation, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var author = status == UserTaskStatus.Completed ? current.Decision!.ActorId : "workflow";
        var next = current with { Status = status, Revision = current.Revision + 1, UpdatedAt = now,
            History = [.. current.History, new(operation, author, now, current.Decision?.Response.Action, current.AssigneeId, current.GroupId)] };
        return journal.TryWriteAsync(next, current.Revision, cancellationToken);
    }

    private static IActorUserTaskJournal Journal(IServiceProvider services) =>
        services.GetRequiredService<IUserTaskStore>() is IActorUserTaskJournal { IsDurable: true } journal
            ? journal
            : throw new InvalidOperationException("User Tasks require the selected durable task journal.");

    private static async ValueTask<UserTaskForm?> ResolveFormAsync(IUserTaskStore journal, IServiceProvider services, string tenantId,
        UserTaskCreation request, CancellationToken cancellationToken)
    {
        UserTaskCreationRules.Validate(request);
        UserTaskJournalProtocol.ValidateData(request.Prefill);
        UserTaskForm? form = null;
        if (request.FormId is not null)
        {
            form = (await journal.FindFormAsync(tenantId, request.FormId, request.FormVersion!, cancellationToken))?.Form ??
                throw new UserTaskException("validation", "The exact form version is unavailable.");
            var providers = services.GetServices<IUserTaskFormProvider>().Where(owner => owner.Provider == form.Provider).ToArray();
            if (providers is not [var provider])
                throw new UserTaskException("unavailable", "The form provider is missing or ambiguous.");
            provider.ValidateDefinition(form);
            var errors = await provider.ValidateResponseAsync(form, request.Prefill, request.Prefill, false, cancellationToken);
            if (errors.Count != 0)
                throw new UserTaskException("validation", "The prefilled values do not match the form.", errors);
        }
        else if (request.Prefill.EnumerateObject().Any())
            throw new UserTaskException("validation", "Prefilled fields require a form.");

        await services.GetRequiredService<IUserTaskAccess>().ValidateAssignmentAsync(tenantId, request.AssigneeId, request.GroupId, cancellationToken);
        return form;
    }
}
