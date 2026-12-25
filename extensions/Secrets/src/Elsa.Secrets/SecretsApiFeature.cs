using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Api.Capabilities.Models;
using Elsa.Api.AspNetCore;
using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Foundation.Identity.Extensions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MinimalEndpoints;

namespace Elsa.Secrets;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Secrets")]
[ManifestFeatureCategory("Security")]
[ManifestFeatureCategory("API")]
[ShellFeature(
    name: "SecretsApi",
    DisplayName = "Secrets API",
    Description = "Provides HTTP endpoints for managing and resolving secret metadata.",
    DependsOn = new object[] { typeof(ApiCapabilitiesFeature) }
)]
public class SecretsApiFeature : IWebShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddElsaEndpoints();
        services.TryAddKeyedSingleton<IEndpointExceptionTranslator, SecretsExceptionTranslator>(SecretsApi.OwnerId);
        services.AddApiCapability(new ApiCapabilityDeclaration(
            "elsa.api.secrets", 1,
            [new("secrets", "secrets"), new("secret-picker", "secrets/picker")],
            "SecretsApi"));
        services.AddSecrets();
        services.AddDynamicEndpointApiExplorerRefresh();
        services.AddPermissionContributor<SecretsPermissionContributor>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment) =>
        SecretsApi.MapSecretsApi(endpoints);
}
