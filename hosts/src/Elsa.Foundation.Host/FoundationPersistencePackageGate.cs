using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Nuplane.Abstractions;
using Nuplane.Abstractions.PackageStoreProtection;
using Nuplane.Loading;

/// <summary>Refuses feed graphs whose EF module declarations would bind a different persistence assembly.</summary>
internal sealed class FoundationPersistencePackageGate : IScopedPackageActivationGate
{
    private const string LegacyPersistenceIdentity = "Elsa.Persistence.EntityFramework";

    public ValueTask<PackageActivationGateResult> EvaluateAsync(PackageActivationContext context, CancellationToken cancellationToken)
    {
        foreach (var package in context.Packages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsLegacyPersistence(package.Id) || UsesLegacyPersistence(package, context.GraphUseLeases, cancellationToken))
                return ValueTask.FromResult(PackageActivationGateResult.Block(
                    $"Package '{package.Id}' uses '{LegacyPersistenceIdentity}'. Use modules built against Elsa.Persistence.EntityFrameworkCore for this host."));
        }

        return ValueTask.FromResult(PackageActivationGateResult.Allow);
    }

    private static bool UsesLegacyPersistence(
        ResolvedPackage package, IReadOnlyList<PackageGraphUseLease> leases, CancellationToken cancellationToken)
    {
        using var read = leases.Count == 0 ? null : leases.Single(lease => lease.Snapshot.Nodes.Any(node =>
            StringComparer.OrdinalIgnoreCase.Equals(node.Install.PackageId, package.Id) &&
            StringComparer.Ordinal.Equals(node.Install.Version, package.Version))).AcquireRead(package.InstallPath);

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var path in Directory.EnumerateFiles(package.InstallPath, "*.dll", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parts = Path.GetRelativePath(package.InstallPath, path).Split(Path.DirectorySeparatorChar);
            if (parts.Length > 1 &&
                !StringComparer.OrdinalIgnoreCase.Equals(parts[0], "lib") &&
                !(parts.Length >= 4 &&
                    StringComparer.OrdinalIgnoreCase.Equals(parts[0], "runtimes") &&
                    StringComparer.OrdinalIgnoreCase.Equals(parts[2], "lib")))
                continue;

            if (UsesLegacyPersistence(path))
                return true;
        }

        return false;
    }

    private static bool UsesLegacyPersistence(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new PEReader(stream);
        try
        {
            if (!reader.HasMetadata)
                return false;

            var metadata = reader.GetMetadataReader();
            return (metadata.IsAssembly && IsLegacyPersistence(metadata.GetString(metadata.GetAssemblyDefinition().Name))) ||
                metadata.AssemblyReferences.Any(reference => IsLegacyPersistence(metadata.GetString(metadata.GetAssemblyReference(reference).Name)));
        }
        catch (BadImageFormatException)
        {
            // A runtime asset may be a native library. It has no managed assembly identity.
            return false;
        }
    }

    private static bool IsLegacyPersistence(string name) =>
        StringComparer.OrdinalIgnoreCase.Equals(name, LegacyPersistenceIdentity);
}
