using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Assistant")]
[ShellFeature(
    name: "Assistant",
    DisplayName = "Assistant",
    Description = "Registers provider-agnostic assistant sessions, policy, context, proposal, streaming, feedback, audit, and provider facade contracts.",
    DependsOn = new object[] { "Events" }
)]
public class AssistantFeature : IShellFeature
{
    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.AddAssistant();
    }
}
