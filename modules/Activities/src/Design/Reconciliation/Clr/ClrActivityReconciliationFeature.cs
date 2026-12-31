using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.Design.Reconciliation.Clr;

/// <summary>
/// Registers the source that contributes the installed activities to the activity catalog. It only contributes an
/// <see cref="IActivityReconciliationSource"/>; the reconciliation feature discovers it from DI.
/// </summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Design")]
[ManifestFeatureCategory("Reconciliation")]
[ShellFeature(
    name: "ClrActivityReconciliation",
    DisplayName = "CLR Activity Reconciliation",
    Description = "Puts the installed activities in the activity catalog.",
    DependsOn = new object[] { "Expressions" }
)]
public class ClrActivityReconciliationFeature : IShellFeature
{
    public ClrReconciliationOptions Options { get; set; } = new();

    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(Options));
        services.AddActivityRegistry();
        services.AddScoped<ClrActivityReconciliationSource>();
        services.AddScoped<IActivityReconciliationSource>(provider => provider.GetRequiredService<ClrActivityReconciliationSource>());
        services.TryAddSingleton<IActivityContractCapabilityCatalog, ClrActivityContractCapabilityCatalog>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivitySerializedShapeSource, ClrActivitySerializedShapeSource>());
    }
}
