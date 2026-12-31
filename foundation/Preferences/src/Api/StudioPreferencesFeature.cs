using CShells.Features;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Studio.Preferences.Api;
using Elsa.Studio.Preferences.Core.Contracts;
using Elsa.Studio.Preferences.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Studio.Preferences.Core;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.studio-preferences")]
[ManifestFeatureCategory("Studio")]
[ShellFeature(
    name: "StudioPreferences",
    DisplayName = "Studio Preferences",
    Description = "Provides governed, user and tenant scoped Studio preference documents.")]
public sealed class StudioPreferencesFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStudioPreferenceNamespace, DashboardPreferenceNamespace>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStudioPreferenceNamespace, AttentionPreferenceNamespace>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStudioPreferenceNamespace, HomeLayoutPreferenceNamespace>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStudioPreferenceNamespace, WorkflowAuthoringPreferenceNamespace>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStudioPreferenceNamespace, WorkflowStartersPreferenceNamespace>());
        services.TryAddSingleton<IStudioPreferenceNamespaceRegistry, StudioPreferenceNamespaceRegistry>();
        services.TryAddSingleton<IStudioPreferenceStore, InMemoryStudioPreferenceStore>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IStudioPreferenceService, StudioPreferenceService>();
        services.AddPermissionContributor<StudioPreferencesPermissionContributor>();
    }
}
