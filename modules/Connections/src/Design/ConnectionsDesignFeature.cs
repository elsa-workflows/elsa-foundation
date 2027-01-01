using CShells.Features;
using Elsa.Connections.Core;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Connections.Design;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Connections")]
[ManifestFeatureCategory("Design")]
[ShellFeature(
    name: "ConnectionsDesign",
    DisplayName = "Connections Design",
    Description = "Promotion-time connection gate: missing or wrong-type connections block; NeedsAuthorization warns only.",
    DependsOn = new object[] { "Connections", "WorkflowDesignValidations" }
)]
public class ConnectionsDesignFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddElsaConnections();
        services.AddHttpContextAccessor();
        services.AddScoped<IConnectionPublishTenantAccessor, PersistenceScopeConnectionPublishTenantAccessor>();
        services.AddScoped<IDraftValidator, ConnectionDraftValidator>();
    }
}
