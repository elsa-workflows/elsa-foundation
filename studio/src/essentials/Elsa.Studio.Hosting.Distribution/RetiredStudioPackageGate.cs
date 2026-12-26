using Nuplane.Loading;

namespace Elsa.Studio.Hosting.Distribution;

// Previous previews shipped this add-on as a package. A retained feed or package selection can still
// contain the archive, so refuse activation before CShells can discover its feature.
internal sealed class RetiredStudioPackageGate : IPackagePathIndependentActivationGate
{
    internal static bool IsRetired(string packageId) =>
        string.Equals(packageId, "Elsa.Studio.ExtensionBuilder", StringComparison.OrdinalIgnoreCase);

    public ValueTask<PackageActivationGateResult> EvaluateAsync(PackageActivationContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(context.Packages.Any(package => IsRetired(package.Id))
            ? PackageActivationGateResult.Block("Extension Builder has been removed from Elsa Studio.")
            : PackageActivationGateResult.Allow);
    }
}
