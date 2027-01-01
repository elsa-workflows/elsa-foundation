using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Api.Capabilities.Models;
using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Api.AspNetCore;
using Elsa.Connections.Authorization;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Management.Update;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MinimalEndpoints;

namespace Elsa.Connections;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Connections")]
[ManifestFeatureCategory("Security")]
[ManifestFeatureCategory("API")]
[ShellFeature(
    name: "ConnectionsApi",
    DisplayName = "Connections API",
    Description = "Provides HTTP endpoints for managing service connections and the OAuth callback.",
    DependsOn = new object[] { "Connections", typeof(ApiCapabilitiesFeature) }
)]
public class ConnectionsApiFeature : IWebShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddElsaEndpoints();
        services.TryAddKeyedSingleton<IEndpointFaultRenderer, ConnectionCredentialWriteFaultRenderer>(ConnectionsApi.OwnerId);
        services.TryAddKeyedSingleton<IEndpointExceptionTranslator, ConnectionsExceptionTranslator>(ConnectionsApi.OwnerId);
        services.AddApiCapability(new ApiCapabilityDeclaration(
            "elsa.api.connections", 1,
            [new("connections", "connections"), new("connection-picker", "connections/picker")],
            "ConnectionsApi"));
        services.AddElsaConnections();
        services.AddHttpContextAccessor();
        services.AddDynamicEndpointApiExplorerRefresh();
        services.AddPermissionContributor<ConnectionsPermissionContributor>();
        services.Replace(ServiceDescriptor.Scoped<IConnectionPermissionGate, HttpContextConnectionPermissionGate>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment) =>
        ConnectionsApi.MapConnectionsApi(endpoints);
}
