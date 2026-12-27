using Nuplane.Loading;

/// <summary>Refuses feed graphs whose EF module declarations would bind a different persistence assembly.</summary>
internal sealed class FoundationPersistencePackageGate : IPackageActivationGate
{
    private const string LegacyPersistencePackage = "Elsa.Persistence.EntityFramework";

    public ValueTask<PackageActivationGateResult> EvaluateAsync(PackageActivationContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(context.Packages.Any(package =>
                StringComparer.OrdinalIgnoreCase.Equals(package.Id, LegacyPersistencePackage))
            ? PackageActivationGateResult.Block(
                $"The package graph depends on '{LegacyPersistencePackage}'. Use modules built against Elsa.Persistence.EntityFrameworkCore for this host.")
            : PackageActivationGateResult.Allow);
    }
}
