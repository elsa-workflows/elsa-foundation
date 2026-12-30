using System.Text.Json;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.UserTasks;

using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

/// <summary>Creates durable human work and waits for its accepted response through one exact invocation-local wait.</summary>
[Activities.Activity(CreateUserTask.ActivityType, Icon = "ClipboardCheck")]
[Activities.Version("2.0.2")]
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

        var identity = UserTaskWork.Identity(context.RunId, context.EffectKey);
        var request = new UserTaskCreation(context.RunId, identity, context.ActivityId, identity, Title, Description,
            AssigneeId, GroupId, Actions.ToArray(), OptionalFormActions.ToArray(), null, Prefill, FormId, FormVersion);
        return new(Suspend(new(identity, request), UserTaskWork.Bookmark.Open(request)));
    }

    protected override ValueTask<Activities.ActivityTransition> ResumeAsync(Activities.ActivityExecutionContext context,
        UserTaskWait state, JsonElement? payload) =>
        new(UserTaskWork.Bookmark.Resume(
            new(state.TaskId, state.Request, state.Opened, state.CompletionId, state.Retry), payload,
            static (next, wait) => Suspend(new(next.Id, next.Request, next.Opened, next.CompletionId, next.Retry), wait),
            static response => Complete(new(response.TaskId, response.CompletionId, response.Action, response.Data), response.Action),
            static () => Fault("user-task.open-refused", "The task could not be opened."),
            static () => Fault("user-task.response-invalid", "The accepted task response does not belong to this wait.")));

    protected override ValueTask<Activities.ActivityTransition?> OnCancelled(Activities.ActivityExecutionContext context,
        UserTaskWait state) => new(UserTaskWork.Bookmark.Cancel(state.TaskId));
}

public sealed record UserTaskWait(string TaskId, UserTaskCreation Request, bool Opened = false,
    string? CompletionId = null, bool Retry = false);
