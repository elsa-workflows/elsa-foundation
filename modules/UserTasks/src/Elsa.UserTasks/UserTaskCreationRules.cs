using System.Text.Json;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.UserTasks;

internal static class UserTaskCreationRules
{
    /// <summary>Refuses a task that nobody could complete, and returns the exact form version to store with it.</summary>
    internal static async ValueTask<UserTaskForm?> ValidateAsync(UserTaskCreation request, string tenantId, IUserTaskStore journal,
        IServiceProvider services, CancellationToken cancellationToken)
    {
        ValidateFields(request);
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

    private static void ValidateFields(UserTaskCreation request)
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
