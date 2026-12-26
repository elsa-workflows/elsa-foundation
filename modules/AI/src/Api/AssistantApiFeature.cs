using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Api.Capabilities.Models;
using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Api.AspNetCore;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MinimalEndpoints;

namespace Elsa.AI.Api;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Assistant")]
[ShellFeature(
    name: "AssistantApi",
    DisplayName = "Assistant API",
    Description = "Exposes the assistant bootstrap, session, message, stream, proposal, feedback, and audit endpoints behind provider-neutral assistant contracts.",
    DependsOn = new object[] { typeof(AssistantFeature), typeof(ApiCapabilitiesFeature) }
)]
public class AssistantApiFeature : AssistantFeature, IWebShellFeature
{
    public override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddElsaEndpoints();
        services.AddApiCapability(new ApiCapabilityDeclaration(
            "elsa.api.assistant", 1,
            [new("assistant-bootstrap", "_elsa/assistant/bootstrap"), new("assistant-sessions", "_elsa/assistant/sessions")],
            "AssistantApi"));
        services.AddAssistantApi();
        services.AddDynamicEndpointApiExplorerRefresh();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment) =>
        AssistantApi.MapAssistantApi(endpoints);
}
