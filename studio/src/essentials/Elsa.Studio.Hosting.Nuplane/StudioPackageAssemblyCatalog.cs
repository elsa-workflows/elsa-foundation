using global::Nuplane.Loading;

namespace Elsa.Studio.Hosting.Nuplane;

// Keep a retained preview package out of Studio's shell discovery without changing Nuplane's package selection.
internal sealed class StudioPackageAssemblyCatalog(IPackageAssemblyCatalog inner) : IPackageAssemblyCatalog
{
    internal static bool IsRetired(string packageId) =>
        string.Equals(packageId, "Elsa.Studio.ExtensionBuilder", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<PackageAssemblies>> GetPackagedAssembliesAsync(CancellationToken cancellationToken) =>
        (await inner.GetPackagedAssembliesAsync(cancellationToken)).Where(package => !IsRetired(package.PackageId)).ToArray();

    public Task<PackageAssemblies?> GetPackagedAssembliesAsync(string packageId, CancellationToken cancellationToken) =>
        IsRetired(packageId) ? Task.FromResult<PackageAssemblies?>(null) : inner.GetPackagedAssembliesAsync(packageId, cancellationToken);
}
