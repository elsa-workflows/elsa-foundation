using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CShells.Hosting;
using NuGet.RuntimeModel;
using Nuplane.Abstractions;
using Nuplane.Abstractions.PackageStoreProtection;
using Nuplane.Loading;

/// <summary>Refuses feed graphs whose EF module declarations would bind a different persistence assembly.</summary>
internal sealed class FoundationPersistencePackageGate : IScopedPackageActivationGate
{
    private const string LegacyPersistenceIdentity = "Elsa.Persistence.EntityFramework";
    private static readonly Version HostFramework = new FrameworkName(AppContext.TargetFrameworkName!).Version;
    private static readonly Version NetStandardCompatibility = new(2, 1);
    private static readonly Lazy<string[]> RuntimeIdentifiers = new(GetRuntimeIdentifiers);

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

        foreach (var path in GetRuntimeAssemblies(package.InstallPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (UsesLegacyPersistence(path))
                return true;
        }

        return false;
    }

    private static IEnumerable<string> GetRuntimeAssemblies(string installPath)
    {
        // Follow Nuplane's RID-first selection, then lib, then the recursive install-root fallback.
        foreach (var rid in RuntimeIdentifiers.Value)
        {
            var runtimeLib = Path.Combine(installPath, "runtimes", rid, "lib");
            var frameworks = GetFrameworkDirectories(runtimeLib);
            var selected = SelectFrameworkDirectory(frameworks);
            if (selected is null)
                continue;

            var assets = EnumerateAssemblies(selected, installPath).ToArray();
            if (assets.Length > 0)
                return assets;
        }

        var lib = Path.Combine(installPath, "lib");
        if (!Directory.Exists(lib))
            return EnumerateAssemblies(installPath, installPath);

        var libraryFrameworks = GetFrameworkDirectories(lib);
        if (libraryFrameworks.Length == 0)
            return EnumerateAssemblies(lib, installPath);

        var selectedLibrary = SelectFrameworkDirectory(libraryFrameworks);
        return selectedLibrary is null ? [] : EnumerateAssemblies(selectedLibrary, installPath);
    }

    private static FrameworkDirectory[] GetFrameworkDirectories(string path) =>
        !Directory.Exists(path)
            ? []
            : Directory.EnumerateDirectories(path).Select(ParseFrameworkDirectory).OfType<FrameworkDirectory>().ToArray();

    private static FrameworkDirectory? ParseFrameworkDirectory(string path)
    {
        const string netStandard = "netstandard";
        const string net = "net";
        var name = Path.GetFileName(path);
        if (name.StartsWith(netStandard, StringComparison.OrdinalIgnoreCase) &&
            Version.TryParse(name.AsSpan(netStandard.Length), out var standard))
            return new(path, new Version(standard.Major, standard.Minor), FrameworkKind.NetStandard);

        if (!name.StartsWith(net, StringComparison.OrdinalIgnoreCase))
            return null;

        var version = name.AsSpan(net.Length);
        if (Version.TryParse(version, out var current))
            return new(path, new Version(current.Major, current.Minor), FrameworkKind.Net);

        // Recognize .NET Framework directories so they do not trigger the unstructured lib fallback.
        return version.Length is 2 or 3 && name[net.Length..].All(char.IsDigit)
            ? new(path, new Version(), FrameworkKind.NetFramework)
            : null;
    }

    private static string? SelectFrameworkDirectory(FrameworkDirectory[] candidates) =>
        HighestCompatible(candidates, FrameworkKind.Net, HostFramework) ??
        HighestCompatible(candidates, FrameworkKind.NetStandard, NetStandardCompatibility);

    private static string? HighestCompatible(FrameworkDirectory[] candidates, FrameworkKind kind, Version maximum) =>
        candidates.Where(candidate => candidate.Kind == kind && candidate.Version <= maximum)
            .OrderByDescending(candidate => candidate.Version).FirstOrDefault()?.Path;

    private static IEnumerable<string> EnumerateAssemblies(string path, string installPath) =>
        Directory.EnumerateFiles(path, "*.dll", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = FileAttributes.ReparsePoint
        }).Where(candidate =>
        {
            var parts = Path.GetRelativePath(installPath, candidate).Split(Path.DirectorySeparatorChar);
            return parts.Length < 3 ||
                !StringComparer.OrdinalIgnoreCase.Equals(parts[0], "runtimes") ||
                !StringComparer.OrdinalIgnoreCase.Equals(parts[2], "native");
        });

    private static string[] GetRuntimeIdentifiers()
    {
        // Nuplane embeds the NuGet RID fallback graph in its loading assembly.
        using var graph = typeof(NuplaneHostIntegratedLoader).Assembly
            .GetManifestResourceStream("Nuplane.Loading.RuntimeIdentifierGraph.json");
        var runtime = RuntimeInformation.RuntimeIdentifier;
        return graph is null
            ? [runtime]
            : JsonRuntimeFormat.ReadRuntimeGraph(graph).ExpandRuntime(runtime).Prepend(runtime)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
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

    private sealed record FrameworkDirectory(string Path, Version Version, FrameworkKind Kind);

    private enum FrameworkKind { Net, NetStandard, NetFramework }

    private static bool IsLegacyPersistence(string name) =>
        StringComparer.OrdinalIgnoreCase.Equals(name, LegacyPersistenceIdentity);
}

/// <summary>Package activation belongs to the host's Nuplane runtime.</summary>
internal sealed class FoundationPackageServiceExclusions : IShellServiceExclusionProvider
{
    public IEnumerable<Type> GetExcludedServiceTypes() => [typeof(IPackageActivationGate)];
}
