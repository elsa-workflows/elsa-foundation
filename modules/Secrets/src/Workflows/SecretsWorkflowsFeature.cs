using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Secrets.Workflows;

/// <summary>Registers the workflow secret resolver in a workflow engine shell.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Secrets")]
[ManifestFeatureCategory("Workflows")]
[ShellFeature(
    name: "SecretsWorkflows",
    DisplayName = "Workflow Secret Resolution",
    Description = "Registers the workflow secret resolver and validates its composition.",
    DependsOn = new object[] { "Secrets", "ActivitiesRuntimeHosting" })]
public sealed class SecretsWorkflowsFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) => services.AddSecretsWorkflows();
}
