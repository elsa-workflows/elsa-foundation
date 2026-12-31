using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Decisions.Workflows;

/// <summary>Registers decision authoring, immutable workflow pins, execution and controlled disclosure for the workflow engine.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.decisions")]
[ManifestFeatureCategory("Decisions")]
[ManifestFeatureCategory("Workflows")]
[ShellFeature(name: "DecisionsWorkflows", DisplayName = "Decision Workflows",
    Description = "Evaluates exact published decisions in workflows.",
    DependsOn = new object[] { "DecisionsApi", "ActivitiesRuntimeHosting",
        "WorkflowsRuntimeHosting", "WorkflowsRuntimeApi", "WorkflowsPublishingApi" })]
public sealed class DecisionsWorkflowsFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddDecisionsWorkflows();
        DecisionsWorkflowsRegistration.AddHttpPublisher(services);
    }
}
