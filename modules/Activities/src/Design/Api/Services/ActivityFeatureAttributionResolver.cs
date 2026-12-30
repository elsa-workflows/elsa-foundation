using CShells.Features;
using Elsa.Activities.Design.Api.Contracts;

namespace Elsa.Activities.Design.Api.Services;

/// <summary>
/// Default <see cref="IActivityFeatureAttributionResolver"/>: maps the assembly of the activity's class or source to the shell feature whose
/// startup type lives in that assembly (from the CShells runtime feature catalog). The catalog is optional so a host
/// without CShells degrades to null attribution instead of failing catalog reads.
/// </summary>
internal sealed class ActivityFeatureAttributionResolver(IRuntimeFeatureCatalog? featureCatalog = null) : IActivityFeatureAttributionResolver
{
    // Built once per resolver instance (scoped lifetime). A benign race merely computes the index twice;
    // that is thread-safe enough for scoped use.
    private Dictionary<string, string>? _featureIdByAssemblyName;

    public async ValueTask<string?> ResolveProvidingFeatureAsync(Type provider, CancellationToken cancellationToken)
    {
        if (featureCatalog is null)
            return null;

        var index = _featureIdByAssemblyName ??= await BuildIndexAsync(featureCatalog, cancellationToken);
        var assemblyName = provider.Assembly.GetName().Name;
        return assemblyName is not null && index.TryGetValue(assemblyName, out var featureId) ? featureId : null;
    }

    private static async Task<Dictionary<string, string>> BuildIndexAsync(
        IRuntimeFeatureCatalog featureCatalog,
        CancellationToken cancellationToken)
    {
        var snapshot = await featureCatalog.GetSnapshotAsync(cancellationToken);
        return snapshot.FeatureDescriptors
            .Where(descriptor => !string.IsNullOrWhiteSpace(descriptor.Id))
            .Select(descriptor => (AssemblyName: descriptor.StartupType?.Assembly.GetName().Name, FeatureId: descriptor.Id))
            .Where(entry => entry.AssemblyName is not null)
            .GroupBy(entry => entry.AssemblyName!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                // Multiple features in one assembly: keep the first ordinal-sorted id for determinism.
                group => group.Select(entry => entry.FeatureId).Min(StringComparer.Ordinal)!,
                StringComparer.Ordinal);
    }
}
