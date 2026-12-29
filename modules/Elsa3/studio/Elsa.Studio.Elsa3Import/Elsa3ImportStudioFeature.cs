using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Studio.Core.Attributes;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Studio.Elsa3Import;

[ManifestRuntimeKind(ElsaRuntimeKinds.Studio)]
[ManifestFeatureCategory("Studio")]
[ManifestFeatureCategory("Migration")]
[StudioModule("elsa3-import", "Import from Elsa 3", "navigation", "routes", "http", "activity-definition-collection-actions")]
[ShellFeature(
    name: "Elsa3ImportStudio",
    DisplayName = "Import from Elsa 3",
    Description = "Imports Elsa 3 workflow exports through the selected backend's migration API.",
    DependsOn = new object[] { "WorkflowsStudio" })]
public sealed class Elsa3ImportStudioFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) { }
}