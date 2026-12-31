using System.Security.Claims;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.UserTasks;

// Dedicated plant readers see both inboxes. Decisions run as the authenticated assignee.
// The application exposes no task administration operations.
internal sealed class PlantAccess(IHttpContextAccessor context) : IUserTaskAccess
{
    private ClaimsPrincipal? User => context.HttpContext?.User;

    public ValueTask<UserTaskActor> GetActorAsync(CancellationToken cancellationToken = default)
    {
        var user = User;
        var read = user?.HasClaim("elsascript", "read") == true;
        return new(new UserTaskActor(PersistenceScope.DefaultValue, user?.FindFirstValue(ClaimTypes.NameIdentifier) ?? "plant",
            new HashSet<string>(), read, user?.HasClaim("elsascript", "decide") == true, read, false));
    }

    public ValueTask AuthorizeAsync(UserTaskRecord task, string operation, CancellationToken cancellationToken = default)
    {
        if (operation == "read" && User?.HasClaim("elsascript", "read") == true ||
            operation == "act" && User?.HasClaim("elsascript", "decide") == true &&
            task.AssigneeId == User.FindFirstValue(ClaimTypes.NameIdentifier))
            return ValidateAssignmentAsync(task.TenantId, task.AssigneeId, task.GroupId, cancellationToken);
        throw new UnauthorizedAccessException();
    }

    public ValueTask ValidateAssignmentAsync(string tenantId, string? assigneeId, string? groupId,
        CancellationToken cancellationToken = default) =>
        tenantId == PersistenceScope.DefaultValue && assigneeId is "manager" or "finance" && groupId == null
            ? ValueTask.CompletedTask : throw new UnauthorizedAccessException("Unknown plant assignee.");
}
