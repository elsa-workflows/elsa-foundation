using CShells.Features;
using CShells.Lifecycle;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Studio.Dashboard.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Studio.Dashboard.Management;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.dashboards")]
[ManifestFeatureCategory("Studio")]
[ShellFeature(name: "StudioDashboardManagement", DisplayName = "Studio Dashboard Management",
    Description = "Provides validated native dashboard queries and saved definitions.", DependsOn = ["Events"])]
public class DashboardManagementFeature : IShellFeature
{
    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.AddDashboardManagement();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IShellInitializer>(new DashboardManagementCompositionGuard(services)));
    }
}
