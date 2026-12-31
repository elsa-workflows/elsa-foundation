using System.Text.Json;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.UserTasks;

using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

/// <summary>Creates durable human work and waits for its accepted response through one exact invocation-local wait.</summary>
[Activities.Activity(CreateUserTask.ActivityType, Icon = "ClipboardCheck")]
[Activities.Version("2.0.3")]
[Activities.ActivityValueOutcomes(nameof(Actions), SelectsOnEveryCompletion = true)]
[Activities.RefusesSecretBinding(nameof(Title), Activities.SecretBindingRefusalReason.PersistedByActivity)]
[Activities.RefusesSecretBinding(nameof(Description), Activities.SecretBindingRefusalReason.PersistedByActivity)]
[Activities.RefusesSecretBinding(nameof(AssigneeId), Activities.SecretBindingRefusalReason.PersistedByActivity)]
[Activities.RefusesSecretBinding(nameof(GroupId), Activities.SecretBindingRefusalReason.PersistedByActivity)]
[Activities.RefusesSecretBinding(nameof(Actions), Activities.SecretBindingRefusalReason.FixedAtPublish)]
[Activities.RefusesSecretBinding(nameof(OptionalFormActions), Activities.SecretBindingRefusalReason.PersistedByActivity)]
[Activities.RefusesSecretBinding(nameof(FormId), Activities.SecretBindingRefusalReason.PersistedByActivity)]
[Activities.RefusesSecretBinding(nameof(FormVersion), Activities.SecretBindingRefusalReason.PersistedByActivity)]
[Activities.RefusesSecretBinding(nameof(Prefill), Activities.SecretBindingRefusalReason.PersistedByActivity)]
public sealed class CreateUserTask : Activities.StatefulActivity<UserTaskActivityResult, UserTaskWait, JsonElement?>
{
    public const string ActivityType = "Elsa.CreateUserTask";
    private static readonly TimeSpan SettleRetryDelay = TimeSpan.FromSeconds(5);

    [Activities.ActivityInput(DefaultValue = "User task", DefaultSyntax = "Literal")] public string Title { get; set; } = "User task";
    [Activities.ActivityInput(UIHint = Activities.ActivityInputUIHints.MultiLine)] public string? Description { get; set; }
    [Activities.ActivityInput(UIHint = "user-task-user")] public string? AssigneeId { get; set; }
    [Activities.ActivityInput(UIHint = "user-task-group")] public string? GroupId { get; set; }
    [Activities.ActivityInput(UIHint = "user-task-actions", DefaultValue = "[\"Approve\",\"Reject\"]", DefaultSyntax = "Object")] public ICollection<string> Actions { get; set; } = ["Approve", "Reject"];
    [Activities.ActivityInput(DefaultValue = "[]", DefaultSyntax = "Object")] public ICollection<string> OptionalFormActions { get; set; } = [];
    [Activities.ActivityInput(UIHint = "user-task-form")] public string? FormId { get; set; }
    [Activities.ActivityInput(UIHint = "user-task-form-version")] public string? FormVersion { get; set; }
    [Activities.ActivityInput(DefaultValue = "{}", DefaultSyntax = "Object")] public JsonElement Prefill { get; set; } = JsonSerializer.SerializeToElement(new { }, JsonBaseline.Options);

    protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context, JsonElement? start)
    {
        if (Prefill.ValueKind != JsonValueKind.Object)
            return new(Fault("user-task.prefill-invalid", "Task prefill must be an object."));

        var taskId = UserTaskKeys.Identity(context.RunId, context.EffectKey);
        var request = new UserTaskCreation(context.RunId, taskId, context.ActivityId, taskId, Title, Description,
            AssigneeId, GroupId, Actions.ToArray(), OptionalFormActions.ToArray(), null, Prefill, FormId, FormVersion);
        return new(Suspend(new(taskId, request), Open(request)));
    }

    protected override ValueTask<Activities.ActivityTransition> ResumeAsync(Activities.ActivityExecutionContext context,
        UserTaskWait state, JsonElement? payload) => new(state switch
        {
            { Retry: true } => TryAgain(state),
            { CompletionId: { } completionId } => Finish(state, completionId, payload),
            { Opened: true } => AcceptAnswer(state, payload),
            _ => WaitForAnswer(state, payload)
        });

    protected override ValueTask<Activities.ActivityTransition?> OnCancelled(Activities.ActivityExecutionContext context,
        UserTaskWait state) => new(new Activities.ActivityTransition(Activities.ActivityTransitionKind.Complete)
            .With(Activities.Effect.StartJob(UserTaskJobs.Close, new(state.TaskId, null))));

    private static Activities.ActivityTransition WaitForAnswer(UserTaskWait state, JsonElement? payload)
    {
        var opened = UserTaskJobs.Open.ReadResult(payload);
        // Open again at once. A delay here would drop the wait that the task is tied to.
        if (opened is { Retry: true }) return Suspend(state, Open(state.Request));
        return opened is { Value: true }
            ? Suspend(state with { Opened = true }, Activities.Wait.On(UserTaskKeys.Answer(state.TaskId)))
            : Fault("user-task.open-refused", "The task could not be opened.");
    }

    private static Activities.ActivityTransition AcceptAnswer(UserTaskWait state, JsonElement? payload) =>
        payload?.Deserialize<UserTaskSignal>(JsonBaseline.Options) is { CompletionId: { Length: > 0 } completionId } signal &&
        signal.TaskId == state.TaskId
            ? Suspend(state with { CompletionId = completionId }, Settle(state.TaskId, completionId))
            : InvalidResponse();

    private static Activities.ActivityTransition Finish(UserTaskWait state, string completionId, JsonElement? payload)
    {
        var settled = UserTaskJobs.Settle.ReadResult(payload);
        if (settled is { Retry: true }) return Suspend(state with { Retry = true }, Activities.Wait.For(SettleRetryDelay));
        return settled?.Value is { } response && response.TaskId == state.TaskId && response.CompletionId == completionId
            ? Complete(new(response.TaskId, response.CompletionId, response.Action, response.Data), response.Action)
            : InvalidResponse();
    }

    private static Activities.ActivityTransition TryAgain(UserTaskWait state) => Suspend(state with { Retry = false },
        state.CompletionId is { } completionId ? Settle(state.TaskId, completionId) : Open(state.Request));

    private static Activities.Wait Open(UserTaskCreation request) =>
        Activities.Wait.ForJob(UserTaskJobs.Open, request, opensTrackedWait: true);

    private static Activities.Wait Settle(string taskId, string completionId) =>
        Activities.Wait.ForJob(UserTaskJobs.Settle, new(taskId, completionId));

    private static Activities.ActivityTransition InvalidResponse() =>
        Fault("user-task.response-invalid", "The accepted task response does not belong to this wait.");
}
