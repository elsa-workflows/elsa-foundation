using CShells.Features;
using Elsa.Activities.Sequence.Internal;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.Sequence;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Composition")]
[ShellFeature(
    name: "ActivitiesSequence",
    DisplayName = "Activities Sequence",
    Description = "Sequence composite activity and executable-node child slot contracts."
)]
public class ActivitiesSequenceFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddActivity<Activities.Sequence>();
        services.AddSingleton<IActivityStructureHandler, SequenceStructureHandler>();
        // Tells the trigger binding preflight that a run always enters a Sequence at its first child (spec 238).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStructuralStartEntryProvider, SequenceStartEntryProvider>());
    }
}
