using CShells.Features;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.Graph.Runtime;

/// <summary>Provides graph activity capabilities and descriptors for hosts with their own workflow runner.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Runtime")]
[ManifestFeatureCategory("Composition")]
[ShellFeature(
    name: "ActivitiesGraphRuntimeHosting",
    DisplayName = "Activities Graph Hosting",
    Description = "Runtime construction and activity-execution scoping for reusable activity graphs.",
    DependsOn = new object[] { "ActivitiesRuntimeHosting" })]
public sealed class GraphActivitiesRuntimeHostingFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddActivity<Activities.Complete>();

        // Distinct type per capability -- see GraphActivityConsumerCapability's remarks.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRuntimeActivityConsumerCapability, GraphActivityConsumerCapability>());
    }
}
