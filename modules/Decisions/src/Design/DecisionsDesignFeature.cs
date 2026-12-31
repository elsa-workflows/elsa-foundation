using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Decisions.Design;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.decisions")]
[ManifestFeatureCategory("Decisions")]
[ShellFeature(name: "DecisionsDesign", DisplayName = "Decisions Design", Description = "Manages reusable decision assets, publication and saved cases.", DependsOn = new object[] { "Decisions" })]
public class DecisionsDesignFeature : IShellFeature
{
    [ManifestSetting(DisplayName = "Retain detailed test history", Description = "Retain protected test inputs and comparisons; disabled by default.", Category = "Privacy")]
    public bool RetainDetailedTestHistory { get; set; }

    public virtual void ConfigureServices(IServiceCollection services) => services.AddDecisionsDesign(new() { RetainDetailedTestHistory = RetainDetailedTestHistory });
}
