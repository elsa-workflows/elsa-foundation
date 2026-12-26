using CShells.Features;
using Elsa.Activities.Bpmn.Activities;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Activities.Bpmn;

/// <summary>Adds the BPMN activities. The workflow engine does not run BPMN yet (#2907), so publishing refuses them.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Composition")]
[ShellFeature(
    name: "ActivitiesBpmn",
    DisplayName = "Activities BPMN",
    Description = "The BPMN 2.0 process and decision activities, for authoring only."
)]
public class ActivitiesBpmnFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddActivity<BpmnProcess>(Unavailable);
        services.AddActivity<BpmnDecision>(Unavailable);
    }

    private static void Unavailable(ActivityRegistrationOptions options) =>
        options.UnavailableWhen(_ => BpmnProcess.Unavailable);
}
