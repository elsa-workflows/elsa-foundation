using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>The permissions of the publishing API, for a host that does not serve that API.</summary>
internal sealed class PublishingPermissions : IPermissionContributor
{
    public string OwnerId => "Elsa.Workflows.Publishing.Api";

    public IEnumerable<Permission> Contribute() =>
    [
        new("workflows/publishing:read", "Read workflow publications", "Workflow publishing", "Read workflow publication state."),
        new("workflows/publishing:manage", "Manage workflow publications", "Workflow publishing", "Publish and retract workflow versions.")
    ];
}
