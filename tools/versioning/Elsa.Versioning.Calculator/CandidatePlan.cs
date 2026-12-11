namespace Elsa.Versioning.Calculator;

/// <summary>The exact source, publication ledger and dependency map approved for candidate planning.</summary>
internal sealed record CandidatePlanPin(string SourceCommit, string PublishStateRevision, string DependencyMapSha256);

/// <summary>A selected backend package and its project identity in the pinned dependency map.</summary>
internal sealed record CandidatePackage(string PackageId, string ProjectPath, string VersionLine);

/// <summary>A selected package's stable identity, including whether the numeric computation advances it.</summary>
internal sealed record CandidatePackageVersion(CandidatePackage Package, ComputedPackage Computation)
{
    public PackageVersionNumber Version => Computation.Version;
    public bool RequiresBuild => Computation.Affected;
}

/// <summary>
/// Validates the pinned inputs and backend package selection for a non-publishing candidate. The caller supplies the
/// observed source and ledger revisions. All reads use local Git objects, and a valid plan carries no publish authority.
/// </summary>
internal sealed class CandidatePlan
{
    private CandidatePlan(CandidatePlanPin pin, MapNode[] approved, MapNode[] selected, string[] firstPartyPackageIds)
    {
        Pin = pin;
        ApprovedPackageIds = Array.AsReadOnly(approved.Select(package => package.PackageId!).ToArray());
        Packages = Array.AsReadOnly(selected.Select(package => new CandidatePackage(package.PackageId!, package.Path, package.Line!)).ToArray());
        FirstPartyPackageIds = Array.AsReadOnly(firstPartyPackageIds);
    }

    public CandidatePlanPin Pin { get; }

    public IReadOnlyList<string> ApprovedPackageIds { get; }

    public IReadOnlyList<CandidatePackage> Packages { get; }

    public IReadOnlyList<string> FirstPartyPackageIds { get; }

    public static CandidatePlan Validate(GitRepository repository, CandidatePlanPin pin, string observedSourceCommit,
        string observedPublishStateRevision, IReadOnlyList<string> approvedPackageIds, IReadOnlyList<string> selectedPackageIds)
    {
        RequirePinnedCommit(repository, pin.SourceCommit, observedSourceCommit, "source commit");
        RequirePinnedCommit(repository, pin.PublishStateRevision, observedPublishStateRevision, "publish-state revision");

        var record = PublishedVersions.Load(repository, observedPublishStateRevision);
        VersionCalculator.RequireForwardOnly(repository, observedSourceCommit, record);

        using var objects = new ObjectCache(repository);
        // A committed map can omit dependency changes even when its project inventory still matches the source.
        var snapshot = new CommitSnapshot(objects, observedSourceCommit, DatasetSource.Derived);
        if (!string.Equals(pin.DependencyMapSha256, snapshot.ComputeMapSha256(), StringComparison.Ordinal))
            throw new VersionGateException("The dependency map derived from the candidate source commit does not match the pinned SHA-256.");

        var lines = VersionLineSettings.Parse(snapshot.ReadFile(VersionLineSettings.RelativePath), $"{VersionLineSettings.RelativePath} at {observedSourceCommit}");
        VersionCalculator.RequireMapDescribesTree(snapshot, lines);

        var approved = ResolvePackages(snapshot.Map, approvedPackageIds, "approved inventory");
        var selected = ResolvePackages(snapshot.Map, selectedPackageIds, "candidate selection");
        var approvedIds = approved.Select(package => package.PackageId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var package in selected)
        {
            if (!approvedIds.Contains(package.PackageId!))
                throw new VersionGateException($"Candidate package '{package.PackageId}' is excluded from the approved inventory.");
        }

        RequireDependencyClosure(snapshot, record, approved, "approved inventory");
        RequireDependencyClosure(snapshot, record, selected, "candidate selection", requireProjectReferences: true);
        RequireUniqueProjectNames(snapshot.Map, selected);

        var firstPartyPackageIds = snapshot.Map.Packable.Values.Select(package => package.PackageId!)
            .Concat(record.Packages.Select(package => package.PackageId))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
        return new CandidatePlan(pin, approved, selected, firstPartyPackageIds);
    }

    /// <summary>Computes stable identities only for this plan's selection, without allocating against live state.</summary>
    public IReadOnlyList<CandidatePackageVersion> ComputeStableVersions(GitRepository repository)
    {
        var record = PublishedVersions.Load(repository, Pin.PublishStateRevision);
        // Keep the historical dataset policy when reproducing the last published inputs.
        var computation = VersionCalculator.Compute(repository, Pin.SourceCommit, record, forced: null,
            builtSource: DatasetSource.Derived, historicalSource: DatasetSource.Auto);
        var selectedLineA = Packages.Where(package => package.VersionLine == "A").Select(package => package.PackageId).ToArray();
        var computedLineA = computation.Packages.Where(package => package.Line == "A").ToArray();
        if (selectedLineA.Length > 0 && computedLineA.Any(package => package.Affected))
        {
            var omitted = computedLineA.Select(package => package.PackageId).Except(selectedLineA, StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal).ToArray();
            if (omitted.Length > 0)
                throw new VersionGateException($"The candidate selection omits members of advancing Line A: {string.Join(", ", omitted)}.");
        }

        var selectedVersions = new List<CandidatePackageVersion>(Packages.Count);
        foreach (var package in Packages)
        {
            var result = computation[package.PackageId];
            if (!result.Affected && result.LastPublished?.Version.Label is not null)
                throw new VersionGateException($"Candidate package '{package.PackageId}' has no numeric advancement from {result.LastPublished.Version}; stripping only the prerelease label is not allowed.");

            selectedVersions.Add(new CandidatePackageVersion(package, result));
        }

        return selectedVersions.AsReadOnly();
    }

    private static void RequireDependencyClosure(CommitSnapshot snapshot, PublishedVersions record, MapNode[] packages, string scope,
        bool requireProjectReferences = false)
    {
        var ids = packages.Select(package => package.PackageId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            var closure = snapshot.ReferenceClosure(package);
            var packageReferences = closure.SelectMany(project => project.Edges)
                .Where(edge => !edge.Internal && (snapshot.Map.Packable.ContainsKey(edge.Id) || record.Find(edge.Id) is not null))
                .Select(edge => edge.Id).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
            var missing = closure.Select(project => project.PackageId).OfType<string>().Concat(packageReferences)
                .Where(id => !ids.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
            if (missing.Length > 0)
                throw new VersionGateException($"Package '{package.PackageId}' requires first-party packages missing from the {scope}: {string.Join(", ", missing)}.");
            if (requireProjectReferences && packageReferences.Length > 0)
                throw new VersionGateException($"Package '{package.PackageId}' reaches first-party PackageReference dependencies that candidate build metadata cannot bound: {string.Join(", ", packageReferences)}.");
        }
    }

    private static void RequireUniqueProjectNames(DependencyMapDataset map, MapNode[] selected)
    {
        // Pack properties match MSBuildProjectName, even when the project consuming them is not a build root.
        var shared = map.Nodes.GroupBy(node => Path.GetFileNameWithoutExtension(node.Path), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key)
            .Intersect(selected.Select(node => Path.GetFileNameWithoutExtension(node.Path)), StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal).ToArray();
        if (shared.Length > 0)
            throw new VersionGateException($"Candidate pack properties cannot distinguish projects named {string.Join(", ", shared)}.");
    }

    private static void RequirePinnedCommit(GitRepository repository, string pinned, string observed, string name)
    {
        if (!GitRepository.IsFullObjectId(pinned) || !string.Equals(pinned, observed, StringComparison.Ordinal))
            throw new VersionGateException($"The candidate {name} does not match its exact pinned commit.");

        if (repository.ResolveCommit(observed) != pinned)
            throw new VersionGateException($"The pinned candidate {name} is not a commit id.");
    }

    private static MapNode[] ResolvePackages(DependencyMapDataset map, IReadOnlyList<string> ids, string scope)
    {
        if (ids.Count == 0)
            throw new VersionGateException($"The {scope} must name at least one package.");

        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = new List<MapNode>();
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id) || !map.Packable.TryGetValue(id, out var package))
                throw new VersionGateException($"The {scope} names unknown package '{id}'.");
            if (!distinct.Add(package.PackageId!))
                throw new VersionGateException($"The {scope} names package '{package.PackageId}' more than once.");
            packages.Add(package);
        }

        return packages.OrderBy(package => package.PackageId, StringComparer.Ordinal).ToArray();
    }
}
