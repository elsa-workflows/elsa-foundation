using CShells.Features;
using Elsa.Api.AspNetCore;
using CShells.AspNetCore.Features;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Api.JavaScript.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Elsa.Workflows.Runtime.Api.JavaScript;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Runtime")]
[ManifestFeatureCategory("API")]
[ShellFeature(
    name: "JavaScriptEndpoints",
    DisplayName = "JavaScript endpoints",
    Description = "Exposes runtime API endpoints for JavaScript workflow activities.",
    DependsOn = new object[] { "JavaScriptJintEngine" }
)]
public sealed class JavaScriptActivitiesEndpointsFeature : IWebShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddElsaEndpoints();
        services.AddPermissionContributor<JavaScriptExecutionPermissionContributor>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment) =>
        JavaScriptExecutionApi.MapJavaScriptExecutionApi(endpoints);
}
