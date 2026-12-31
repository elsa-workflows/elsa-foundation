using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Workflows;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Assistant")]
[ManifestFeatureCategory("Workflows")]
[ShellFeature(
    name: "AssistantWorkflows",
    DisplayName = "Assistant for workflow design",
    Description = "Registers workflow explanation, troubleshooting, and reviewable workflow-change proposal seams for Elsa AI.",
    DependsOn = new object[] { typeof(AssistantFeature) }
)]
public class AssistantWorkflowsFeature : AssistantFeature
{
    public override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddAssistantWorkflows();
    }
}
