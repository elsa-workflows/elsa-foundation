using Elsa.Persistence.Core.Models;
using Elsa.UserTasks;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Microsoft.Extensions.DependencyInjection;

namespace ElsaScript.Hosting.Sqlite;

/// <summary>Hosts with a dedicated read policy may opt into the authorized multi-assignee inbox.</summary>
public sealed record LocalTaskInbox(string View);

public static class LocalApproval
{
    /// <summary>Explicit opt-in to a single trusted manager on this machine. Never use as application authentication.</summary>
    public static IServiceCollection AddLocalManagerApproval(this IServiceCollection services)
    {
        services.AddScoped<IUserTaskAccess, LocalManager>();
        return services.AddApprovalRoute();
    }

    /// <summary>The application must supply its own IUserTaskAccess.</summary>
    public static IServiceCollection AddApprovalRoute(this IServiceCollection services)
    {
        services.AddSingleton(new Route(new("HumanTasks", "requestApproval", "2.0.1",
            new(Shape.Record(new() { ["action"] = new("String") }),
                Shape.Record(new() { ["title"] = new("String"), ["assignee"] = new("String") })),
            new(["task"], "Wait for the assigned manager.", "Elsa.UserTasks"), Activity: CreateUserTask.ActivityType),
            [new("Title", 0, "title", Literal: true), new("AssigneeId", 0, "assignee", Literal: true)],
            new Dictionary<string, object> { ["Actions"] = new[] { "Approve", "Reject" } }));
        return services;
    }
}

// A single trusted identity for this offline demo. No management or group privileges.
internal sealed class LocalManager : IUserTaskAccess
{
    public ValueTask<UserTaskActor> GetActorAsync(CancellationToken cancellationToken = default) =>
        new(new UserTaskActor(PersistenceScope.DefaultValue, "manager", new HashSet<string>(), true, true, false, false));
    public ValueTask AuthorizeAsync(UserTaskRecord task, string operation, CancellationToken cancellationToken = default) =>
        ValidateAssignmentAsync(task.TenantId, task.AssigneeId, task.GroupId, cancellationToken);
    public ValueTask ValidateAssignmentAsync(string tenantId, string? assigneeId, string? groupId, CancellationToken cancellationToken = default) =>
        tenantId == PersistenceScope.DefaultValue && assigneeId == "manager" && groupId == null
            ? ValueTask.CompletedTask : throw new UnauthorizedAccessException("Only local manager assignments are supported.");
}
