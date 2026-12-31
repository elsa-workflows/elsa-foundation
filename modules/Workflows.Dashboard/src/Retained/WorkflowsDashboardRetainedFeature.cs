using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Api.Capabilities.Models;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Dashboard.Core;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Elsa.Workflows.Dashboard;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.dashboards")]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Dashboard")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Workflow Dashboard for retained workflows",
    Description = "Serves the workflow portfolio and the health of retained workflow runs without the legacy runner.",
    DependsOn = new object[] { "WorkflowsDesignApi", "WorkflowDesignValidations", typeof(ApiCapabilitiesFeature) })]
public sealed class WorkflowsDashboardRetainedFeature : IWebShellFeature
{
    public const string FeatureName = "WorkflowsDashboardRetained";

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddWorkflowDashboard();
        services.AddElsaEndpoints();
        services.AddApiCapability(new ApiCapabilityDeclaration(
            "elsa.api.workflow-dashboard", 1,
            [new("workflow-portfolio", "_elsa/workflows/dashboard/definitions"), new("workflow-run-health", "_elsa/workflows/dashboard/runs")],
            FeatureName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPermissionContributor, WorkflowsDashboardPermissionContributor>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment) =>
        WorkflowsDashboardApi.MapWorkflowsDashboardApi(endpoints);
}
