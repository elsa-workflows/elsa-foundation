using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Workflows.Runtime;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Assistant")]
[ManifestFeatureCategory("Workflows")]
[ShellFeature(
    name: "AssistantWorkflowsRuntime",
    DisplayName = "Assistant for workflow runs",
    Description = "Registers read-only assistant context and tools for workflow Executables and exact workflow Runs, read through Workflows Runtime Core under the host's runtime read permission.",
    DependsOn = new object[] { typeof(AssistantFeature) }
)]
public class AssistantWorkflowsRuntimeFeature : AssistantFeature
{
    public override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddAssistantWorkflowsRuntime();
    }
}
