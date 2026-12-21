namespace Elsa.Versioning.Calculator;

/// <summary>Source-bound consumer inputs used by the offline candidate fixtures.</summary>
internal sealed record CandidateConsumerFixture(string SourceCommit, IReadOnlyList<CandidateProfileRoot> ProfileRoots, string HostProjectPath)
{
    public void RequireComputedPins(GitRepository repository, CandidatePlan plan, IReadOnlyList<CandidatePackageVersion> selection)
    {
        if (!StringComparer.Ordinal.Equals(SourceCommit, plan.Pin.SourceCommit))
            throw new VersionGateException("The consumer fixture source commit does not match the candidate source commit.");

        var firstParty = plan.FirstPartyPackageIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byId = selection.ToDictionary(package => package.Package.PackageId, StringComparer.OrdinalIgnoreCase);
        // The profile reader indexes generated props by MSBuild project name, which can differ from PackageId.
        var byProjectName = selection.ToDictionary(package => Path.GetFileNameWithoutExtension(package.Package.ProjectPath),
            StringComparer.OrdinalIgnoreCase);
        foreach (var root in ProfileRoots)
        {
            var selected = byId.GetValueOrDefault(root.PackageId);
            if (selected is null && firstParty.Contains(root.PackageId))
                throw new VersionGateException($"First-party profile root '{root.PackageId}' is missing from the candidate selection.");

            var property = byProjectName.GetValueOrDefault(root.PackageId);
            if (property is not null && property != selected)
                throw new VersionGateException($"The computed profile pin for '{root.PackageId}' belongs to package '{property.Package.PackageId}'.");

            if (root.ExplicitVersion is not { } explicitVersion)
            {
                if (property is null)
                    throw new VersionGateException($"Profile root '{root.PackageId}' has no computed profile pin and needs an exact version.");
                continue;
            }

            if (selected is not null)
            {
                var version = PackProperties.VersionOf(selected.Computation, label: null);
                if (!StringComparer.OrdinalIgnoreCase.Equals(explicitVersion, version))
                    throw new VersionGateException($"Profile root '{root.PackageId}' pins {explicitVersion}, version plan has {version}.");
            }
        }

        using var objects = new ObjectCache(repository);
        var source = new CommitSnapshot(objects, SourceCommit, DatasetSource.Derived);
        if (!source.Map.ByPath.TryGetValue(HostProjectPath, out var host))
            throw new VersionGateException($"Host build project '{HostProjectPath}' is absent from the pinned candidate source.");
        var missing = source.ReferenceClosure(host).Where(project => project.Packable && !byId.ContainsKey(project.PackageId!))
            .Select(project => project.PackageId!).Order(StringComparer.Ordinal).ToArray();
        if (missing.Length != 0)
            throw new VersionGateException($"Host build '{HostProjectPath}' requires computed pins missing from the candidate selection: {string.Join(", ", missing)}.");
    }
}

internal sealed record CandidateProfileRoot(string PackageId, string? ExplicitVersion = null);
