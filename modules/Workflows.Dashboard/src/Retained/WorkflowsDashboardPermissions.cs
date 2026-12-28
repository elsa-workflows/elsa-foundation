using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Workflows.Dashboard;

internal static class WorkflowsDashboardPermissions
{
    public const string Read = "workflows/dashboard:read";
}

internal sealed class WorkflowsDashboardPermissionContributor : IPermissionContributor
{
    public string OwnerId => "Elsa.Workflows.Dashboard";

    public IEnumerable<Permission> Contribute() =>
    [
        new(WorkflowsDashboardPermissions.Read, "Read workflow dashboard", "Workflows", "Read tenant-scoped workflow dashboard statistics.")
    ];
}
