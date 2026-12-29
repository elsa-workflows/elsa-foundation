using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Studio.Core.Attributes;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Studio.AI.Workflows;

[ManifestRuntimeKind(ElsaRuntimeKinds.Studio)]
[ManifestFeatureCategory("Studio")]
[ManifestFeatureCategory("AI")]
[ManifestFeatureCategory("Workflows")]
// The module contributes prompt actions and result renderers only: the workflow context provider and the working-state tool
// contracts belong to Elsa.Studio.Workflows (spec 1193 FR-030), so this manifest declares no context or tool capability.
[StudioModule("assistant-workflows", "Assistant workflows", "ai-prompt-actions", "ai-proposal-renderers", "assistant-workflows", HasStyles = false)]
[ShellFeature(
    name: "AssistantWorkflowsStudio",
    DisplayName = "Assistant for workflows in Studio",
    Description = "Contributes workflow-aware assistant prompt actions and the review card for workflow changes."
)]
public sealed class AssistantWorkflowsStudioFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
    }
}
