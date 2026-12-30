using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Connections.AzureIdentity;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Connections")]
[ManifestFeatureCategory("Security")]
[ShellFeature(
    name: "AzureNamedCredentials",
    DisplayName = "Connections: Azure identity",
    Description = "Lets a connection sign in with a Microsoft Entra token of the host's managed identity or workload identity.",
    DependsOn = new object[] { "Connections" }
)]
public class AzureNamedCredentialsFeature : IShellFeature
{
    /// <inheritdoc />
    public virtual void ConfigureServices(IServiceCollection services) => services.AddAzureNamedCredentials();
}
