extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Workflows.Runtime.Core.UserTasks;

using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.UserTasks;

/// <summary>Creates durable human work and waits for its accepted response through one exact invocation-local wait.</summary>
[Contracts.Activity("Elsa.CreateUserTask", Icon = "ClipboardCheck")]
[Contracts.Version("2.0.0")]
[Contracts.ActivityValueOutcomes(nameof(Actions), SelectsOnEveryCompletion = true)]
[Contracts.RefusesSecretBinding(nameof(Title), Contracts.SecretBindingRefusalReason.PersistedByActivity)]
[Contracts.RefusesSecretBinding(nameof(Description), Contracts.SecretBindingRefusalReason.PersistedByActivity)]
[Contracts.RefusesSecretBinding(nameof(AssigneeId), Contracts.SecretBindingRefusalReason.PersistedByActivity)]
[Contracts.RefusesSecretBinding(nameof(GroupId), Contracts.SecretBindingRefusalReason.PersistedByActivity)]
[Contracts.RefusesSecretBinding(nameof(Actions), Contracts.SecretBindingRefusalReason.FixedAtPublish)]
[Contracts.RefusesSecretBinding(nameof(OptionalFormActions), Contracts.SecretBindingRefusalReason.PersistedByActivity)]
[Contracts.RefusesSecretBinding(nameof(FormId), Contracts.SecretBindingRefusalReason.PersistedByActivity)]
[Contracts.RefusesSecretBinding(nameof(FormVersion), Contracts.SecretBindingRefusalReason.PersistedByActivity)]
[Contracts.RefusesSecretBinding(nameof(Prefill), Contracts.SecretBindingRefusalReason.PersistedByActivity)]
public sealed class CreateUserTask : Contracts.StatefulActivity<UserTaskActivityResult, UserTaskWait, JsonElement?>
{
    public const string ActivityType = UserTaskProtocol.ActivityType;

    [Contracts.ActivityInput(DefaultValue = "User task", DefaultSyntax = "Literal")] public string Title { get; set; } = "User task";
    [Contracts.ActivityInput] public string? Description { get; set; }
    [Contracts.ActivityInput(UIHint = "user-task-user")] public string? AssigneeId { get; set; }
    [Contracts.ActivityInput(UIHint = "user-task-group")] public string? GroupId { get; set; }
    [Contracts.ActivityInput(UIHint = "user-task-actions", DefaultValue = "[\"Approve\",\"Reject\"]", DefaultSyntax = "Object")] public ICollection<string> Actions { get; set; } = ["Approve", "Reject"];
    [Contracts.ActivityInput(DefaultValue = "[]", DefaultSyntax = "Object")] public ICollection<string> OptionalFormActions { get; set; } = [];
    [Contracts.ActivityInput(UIHint = "user-task-form")] public string? FormId { get; set; }
    [Contracts.ActivityInput(UIHint = "user-task-form-version")] public string? FormVersion { get; set; }
    [Contracts.ActivityInput(DefaultValue = "{}", DefaultSyntax = "Object")] public JsonElement Prefill { get; set; } = JsonSerializer.SerializeToElement(new { }, UserTaskWork.Json);

    protected override ValueTask<Contracts.ActivityTransition> ExecuteAsync(Contracts.ActivityExecutionContext context, JsonElement? start)
    {
        if (Prefill.ValueKind != JsonValueKind.Object)
            return new(Fault("user-task.prefill-invalid", "Task prefill must be an object."));

        var identity = UserTaskWork.Identity(context.RunId, context.EffectKey);
        var request = new UserTaskCreation(context.RunId, identity, context.ActivityId, identity, Title, Description,
            AssigneeId, GroupId, Actions.ToArray(), OptionalFormActions.ToArray(), null, Prefill, FormId, FormVersion);
        return new(Open(new(identity, request)));
    }

    protected override ValueTask<Contracts.ActivityTransition> ResumeAsync(Contracts.ActivityExecutionContext context,
        UserTaskWait state, JsonElement? payload)
    {
        if (state.Retry)
            return new(state.CompletionId is null ? Open(state with { Retry = false }) : Settle(state with { Retry = false }));

        if (state.CompletionId is not null)
        {
            var result = UserTaskWork.ReadResult<UserTaskResponse>(payload);
            if (result is { Retry: true }) return new(Retry(state));
            if (result?.Value is not { } response || response.TaskId != state.TaskId || response.CompletionId != state.CompletionId)
                return new(Fault("user-task.response-invalid", "The accepted task response does not belong to this wait."));
            return new(Complete(new(response.TaskId, response.CompletionId, response.Action, response.Data), response.Action));
        }

        if (state.Opened)
        {
            var signal = payload?.Deserialize<UserTaskSignal>(UserTaskWork.Json);
            return new(signal is { CompletionId.Length: > 0 } && signal.TaskId == state.TaskId
                ? Settle(state with { CompletionId = signal.CompletionId })
                : Fault("user-task.response-invalid", "The accepted task response does not belong to this wait."));
        }

        var opened = UserTaskWork.ReadResult<bool>(payload);
        if (opened is { Retry: true }) return new(Open(state));
        if (opened is not { Value: true })
            return new(Fault("user-task.open-refused", "The task could not be opened."));
        return new(Suspend(state with { Opened = true }, Contracts.Wait.On(UserTaskWork.Key(state.TaskId))));
    }

    protected override ValueTask<Contracts.ActivityTransition?> OnCancelled(Contracts.ActivityExecutionContext context,
        UserTaskWait state) => new(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Complete).With(Contracts.Effect.Work(UserTaskWork.CloseName,
            JsonSerializer.SerializeToElement(new UserTaskSignal(state.TaskId, null), UserTaskWork.Json))));

    private static Contracts.ActivityTransition Open(UserTaskWait state) => Suspend(state,
        Contracts.Wait.ForWork(UserTaskWork.OpenName, JsonSerializer.SerializeToElement(state.Request, UserTaskWork.Json), UserTaskWork.JobTimeout, opensTrackedWait: true));

    private static Contracts.ActivityTransition Settle(UserTaskWait state) => Suspend(state,
        Contracts.Wait.ForWork(UserTaskWork.SettleName, JsonSerializer.SerializeToElement(
            new UserTaskSignal(state.TaskId, state.CompletionId), UserTaskWork.Json), UserTaskWork.JobTimeout));

    private static Contracts.ActivityTransition Retry(UserTaskWait state) =>
        Suspend(state with { Retry = true }, Contracts.Wait.For(UserTaskWork.RetryDelay));
}

public sealed record UserTaskWait(string TaskId, UserTaskCreation Request, bool Opened = false,
    string? CompletionId = null, bool Retry = false);
