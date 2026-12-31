using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Api.Capabilities.Models;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MinimalEndpoints;

namespace Elsa.PacedCalls.Api;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Paced calls")]
[ManifestFeatureCategory("API")]
[ShellFeature(name: "PacedCallsApi", DisplayName = "Paced Calls API",
    Description = "Shows which calls wait for external endpoints, and lets an operator pause an endpoint and retry or reject a call.",
    DependsOn = ["PacedCalls", typeof(ApiCapabilitiesFeature)])]
public sealed class PacedCallsApiFeature : IWebShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddElsaEndpoints();
        services.TryAddKeyedSingleton<IEndpointExceptionTranslator, PacedCallsExceptionTranslator>(PacedCallsApi.OwnerId);
        services.AddApiCapability(new ApiCapabilityDeclaration("elsa.api.paced-calls", 1, [new("paced-endpoints", "paced-calls/endpoints")], "PacedCallsApi"));
        services.AddPermissionContributor<PacedCallsPermissionContributor>();
        services.AddHttpContextAccessor();
        services.TryAddScoped<PacedCallsAudit>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment) => PacedCallsApi.MapPacedCallsApi(endpoints);
}
