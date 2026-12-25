using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Reconciliation.Handlers;
using Elsa.Activities.Design.Reconciliation.Options;
using Elsa.Activities.Design.Reconciliation.Services;
using Elsa.Events.Core.Extensions;
using Elsa.Tasks.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.Design.Reconciliation;

/// <summary>
/// Activity-design reconciliation feature. Registers the reconciler, its options, the single
/// startup task that drives a pass, and the universal <see cref="CollectActivityVersions"/>
/// that resolves every registered <see cref="IActivityReconciliationSource"/> from DI. Source
/// modules (installed activities, JSON catalog, …) contribute by registering their own
/// <see cref="IActivityReconciliationSource"/> via their own feature — this feature
/// owns none and is no longer extended by inheritance.
/// </summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Design")]
[ManifestFeatureCategory("Reconciliation")]
[ShellFeature(
    name: "ActivitiesDesignReconciliation",
    DisplayName = "Activities Design Reconciliation",
    Description = "Universal activity-design reconciliation pass; discovers IActivityReconciliationSource contributions from DI."
)]
public class ActivitiesDesignReconciliationFeature : IShellFeature
{
    public ActivityVersionReconcilerOptions ReconcilerOptions { get; set; } = new();

    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(ReconcilerOptions));

        // The content hasher + entity factories are registered by the persistence feature (entity
        // construction lives with persistence); the reconciler consumes the factories.
        services.AddScoped<IActivityVersionReconciler, ActivityVersionReconciler>();
        // Replaceable: the latest refusal of each source-owned version that a publishing bridge refused.
        services.TryAddSingleton<IActivityReconciliationDiagnosticStore, InMemoryActivityReconciliationDiagnosticStore>();

        services.AddScoped<IStartupTask, ActivityVersionReconcilerStartupTask>();

        services.AddEventHandler<ActivityVersionsReconciling, CollectActivityVersions>();
    }
}
