using CShells.Features;
using Elsa.Activities.Flowchart.Internal;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.Flowchart;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Composition")]
[ShellFeature(
    name: "ActivitiesFlowchart",
    DisplayName = "Activities Flowchart",
    Description = "Flowchart composite activity and executable-node graph contracts."
)]
public class ActivitiesFlowchartFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddActivity<Activities.Flowchart>();
        services.AddSingleton<IActivityStructureHandler, FlowchartStructureHandler>();
        // Tells the trigger binding preflight where a run started by a trigger enters a Flowchart (spec 238).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStructuralStartEntryProvider, FlowchartStartEntryProvider>());
    }
}
