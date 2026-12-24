extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Workflows.Runtime.Core.UserTasks;

using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.UserTasks;

/// <summary>Creates durable human work and waits for its accepted response through one exact invocation-local wait.</summary>
[Contracts.Activity("Elsa.CreateUserTask", Icon = "ClipboardCheck")]
[Contracts.Version("2.0.1")]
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
    [Contracts.ActivityInput(DisplayName = "Assignee ID", UIHint = "user-task-user")] public string? AssigneeId { get; set; }
    [Contracts.ActivityInput(UIHint = "user-task-group")] public string? GroupId { get; set; }
    [Contracts.ActivityInput(UIHint = "user-task-actions", DefaultValue = "[\"Approve\",\"Reject\"]", DefaultSyntax = "Object")] public ICollection<string> Actions { get; set; } = ["Approve", "Reject"];
    [Contracts.ActivityInput(DefaultValue = "[]", DefaultSyntax = "Object")] public ICollection<string> OptionalFormActions { get; set; } = [];
    [Contracts.ActivityInput(UIHint = "user-task-form")] public string? FormId { get; set; }
    [Contracts.ActivityInput(UIHint = "user-task-form-version")] public string? FormVersion { get; set; }
    [Contracts.ActivityInput(DefaultValue = "{}", DefaultSyntax = "Object")] public JsonElement Prefill { get; set; } = JsonSerializer.SerializeToElement(new { }, JsonSerializerOptions.Web);

    protected override ValueTask<Contracts.ActivityTransition> ExecuteAsync(Contracts.ActivityExecutionContext context, JsonElement? start)
    {
        if (Prefill.ValueKind != JsonValueKind.Object)
            return new(Fault("user-task.prefill-invalid", "Task prefill must be an object."));

        var identity = UserTaskWork.Identity(context.RunId, context.EffectKey);
        var request = new UserTaskCreation(context.RunId, identity, context.ActivityId, identity, Title, Description,
            AssigneeId, GroupId, Actions.ToArray(), OptionalFormActions.ToArray(), null, Prefill, FormId, FormVersion);
        return new(Suspend(new(identity, request), UserTaskWork.Bookmark.Open(request)));
    }

    protected override ValueTask<Contracts.ActivityTransition> ResumeAsync(Contracts.ActivityExecutionContext context,
        UserTaskWait state, JsonElement? payload) =>
        new(UserTaskWork.Bookmark.Resume(
            new(state.TaskId, state.Request, state.Opened, state.CompletionId, state.Retry), payload,
            static (next, wait) => Suspend(new(next.Id, next.Request, next.Opened, next.CompletionId, next.Retry), wait),
            static response => Complete(new(response.TaskId, response.CompletionId, response.Action, response.Data), response.Action),
            static () => Fault("user-task.open-refused", "The task could not be opened."),
            static () => Fault("user-task.response-invalid", "The accepted task response does not belong to this wait.")));

    protected override ValueTask<Contracts.ActivityTransition?> OnCancelled(Contracts.ActivityExecutionContext context,
        UserTaskWait state) => new(UserTaskWork.Bookmark.Cancel(state.TaskId));
}

public sealed record UserTaskWait(string TaskId, UserTaskCreation Request, bool Opened = false,
    string? CompletionId = null, bool Retry = false);
