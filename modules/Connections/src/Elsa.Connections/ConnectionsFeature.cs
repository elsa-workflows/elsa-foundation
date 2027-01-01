using CShells.Features;
using Elsa.Connections.Core;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Connections;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Connections")]
[ManifestFeatureCategory("Security")]
[ShellFeature(
    name: "Connections",
    DisplayName = "Connections",
    Description = "Registers connection types, storage, management, resolution and the built-in HTTP connection type.",
    DependsOn = new object[] { "Secrets" }
)]
public class ConnectionsFeature : IShellFeature
{
    [ManifestSetting(
        DisplayName = "Public base URL",
        Description = "Public origin used to build the OAuth callback URL at /_elsa/connections/oauth/callback.",
        Category = "OAuth")]
    public string? PublicBaseUrl { get; set; }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddElsaConnections();
        services.Configure<ConnectionsOptions>(options =>
        {
            if (!string.IsNullOrWhiteSpace(PublicBaseUrl))
                options.PublicBaseUrl = PublicBaseUrl;
        });
    }
}
