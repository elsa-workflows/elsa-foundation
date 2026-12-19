using Elsa.Workflows.Runtime.Core.UserTasks;
using System.Text.Json;

namespace Elsa.UserTasks;

internal static class UserTaskCreationRules
{
    internal static void Validate(UserTaskCreation request)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 500)
            throw new UserTaskException("validation", "Enter a task title of 1–500 characters.");
        if (request.Description?.Length > 10000)
            throw new UserTaskException("validation", "Shorten the task description to 10,000 characters or fewer.");
        if (string.IsNullOrWhiteSpace(request.AssigneeId) && string.IsNullOrWhiteSpace(request.GroupId))
            throw new UserTaskException("validation", "Select a task assignee or a group.");
        if (!string.IsNullOrWhiteSpace(request.AssigneeId) && !string.IsNullOrWhiteSpace(request.GroupId))
            throw new UserTaskException("validation", "Choose either an assignee or a group; clear the other assignment.");
        if (request.Actions is null || request.Actions.Count is < 1 or > 20 ||
            request.Actions.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 100 || x != x.Trim() || x == "Unmatched") ||
            request.Actions.Distinct(StringComparer.Ordinal).Count() != request.Actions.Count)
            throw new UserTaskException("validation", "Enter 1–20 unique task actions of 1–100 characters, without surrounding spaces or the reserved name Unmatched.");
        if (request.OptionalFormActions is null || request.OptionalFormActions.Any(x => !request.Actions.Contains(x, StringComparer.Ordinal)))
            throw new UserTaskException("validation", "Optional form actions must match the task's action names.");
        if (request.Prefill.ValueKind != JsonValueKind.Object)
            throw new UserTaskException("validation", "Prefill must be a JSON object, for example {}. Remove quotes around JSON text.");
        if (request.FormId is not null && string.IsNullOrWhiteSpace(request.FormVersion))
            throw new UserTaskException("validation", "Select a published version for the task form.");
    }
}
