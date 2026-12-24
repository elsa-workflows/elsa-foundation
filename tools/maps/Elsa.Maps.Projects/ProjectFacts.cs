using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace Elsa.Maps.Projects;

/// <summary>
/// One project in the repository: a node of the canonical dependency map (spec 149), with the grouping
/// labels the maps report and its typed dependency edges.
/// </summary>
/// <param name="RelativePath">Repo-relative, forward-slashed path to the <c>.csproj</c>; the node's identity.</param>
/// <param name="Name">Assembly/project name, i.e. the file name without <c>.csproj</c>.</param>
/// <param name="Kind"><c>source</c> or <c>test</c>.</param>
/// <param name="Domain">Top-level grouping, e.g. <c>Elsa.Workflows</c>.</param>
/// <param name="SubDomain">Remainder after the domain prefix, or <c>-</c> / <c>(root)</c>.</param>
/// <param name="Role">Heuristic navigation label — not a constitution verdict.</param>
/// <param name="DeclaredTargetFramework">The <c>TargetFramework</c> the project file itself sets; null when inherited.</param>
/// <param name="Packable">Whether packing the project produces a package, with MSBuild's defaults applied.</param>
/// <param name="PackageId">The package identity; null unless <paramref name="Packable"/>.</param>
/// <param name="Line">Version line, <c>A</c> or <c>B</c> (ADR 0067); null unless <paramref name="Packable"/>.</param>
/// <param name="Edges">
/// Direct dependencies — internal edges by target path, then external edges by id and version — followed, on a packable
/// node of the dataset, by its pinned-transitive edges by id and version (<see cref="PinnedTransitiveDependencies"/>).
/// </param>
public sealed record ProjectFacts(
    [property: JsonPropertyName("path")] string RelativePath,
    string Name,
    string Kind,
    string Domain,
    string SubDomain,
    string Role,
    string? DeclaredTargetFramework,
    bool Packable,
    string? PackageId,
    string? Line,
    IReadOnlyList<DependencyEdge> Edges)
{
    /// <summary>Directly referenced project names, ordinally sorted and deduplicated.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> References =>
        Edges.OfType<InternalEdge>().Select(edge => edge.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    /// <summary>Directly referenced external packages, ordered by id and version.</summary>
    [JsonIgnore]
    public IEnumerable<ExternalEdge> Packages => Edges.OfType<ExternalEdge>();

    /// <summary>
    /// The ids of the direct references, package or project, the project file declares <c>PrivateAssets="all"</c>: what
    /// they bring in stays out of the project's nuspec (<see cref="PinnedTransitiveDependencies"/>).
    /// </summary>
    [JsonIgnore]
    public IReadOnlySet<string> PrivateReferences { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A direct dependency on a package identity, typed by whether the target is a project in this repository.</summary>
/// <param name="Id">The target's package identity.</param>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(InternalEdge), "internal")]
[JsonDerivedType(typeof(ExternalEdge), "external")]
[JsonDerivedType(typeof(PinnedTransitiveEdge), "pinned-transitive")]
public abstract record DependencyEdge([property: JsonPropertyOrder(-1)] string Id);

/// <summary>A <c>ProjectReference</c>, resolved against the referencing project's directory as MSBuild resolves it.</summary>
/// <param name="RelativePath">Repo-relative path to the target <c>.csproj</c>.</param>
public sealed record InternalEdge(string Id, [property: JsonPropertyName("path")] string RelativePath) : DependencyEdge(Id)
{
    /// <summary>The target's project name, i.e. its file name without <c>.csproj</c>.</summary>
    [JsonIgnore]
    public string Name => Path.GetFileNameWithoutExtension(RelativePath);

    /// <summary>
    /// Whether the reference only orders the build (<c>ReferenceOutputAssembly="false"</c>), as for a source generator that is
    /// packed. NuGet leaves such a project out of the lock file.
    /// </summary>
    [JsonIgnore]
    public bool IsBuildOnly { get; init; }
}

/// <summary>A <c>PackageReference</c>, with the version central package management resolves for it.</summary>
/// <param name="Version">The declared version; null when neither the reference nor <c>Directory.Packages.props</c> supplies one.</param>
public sealed record ExternalEdge(string Id, string? Version) : DependencyEdge(Id)
{
    /// <summary>The version as the markdown maps print it.</summary>
    [JsonIgnore]
    public string DisplayVersion => Version ?? "(unspecified)";
}

/// <summary>
/// A package the project reaches only through its other dependencies, project references included, whose version
/// <c>Directory.Packages.props</c> pins. With <c>CentralPackageTransitivePinningEnabled</c>, pack writes each one into the
/// project's nuspec as a dependency at the pinned version.
/// </summary>
/// <param name="Version">The pinned version: the one the nuspec declares.</param>
public sealed record PinnedTransitiveEdge(string Id, string Version) : DependencyEdge(Id);

/// <summary>Reads the project graph out of the repository's <c>.csproj</c> files.</summary>
/// <remarks>
/// This is the one scan of the project files (spec 149, FR-001). Every map that describes the project graph
/// is a projection of what it returns, and no map generator reads a <c>.csproj</c> itself. The solution-filter
/// and EF-suite selectors are not maps: they validate <c>Elsa.Server.slnx</c> and read its projects directly.
/// </remarks>
public static class ProjectGraph
{
    /// <summary>Every asset kind <c>PrivateAssets</c> can name; listing them all suppresses as <c>all</c> does.</summary>
    private static readonly string[] AllAssets = ["runtime", "compile", "build", "contentFiles", "native", "analyzers", "buildTransitive"];

    /// <summary>Reads every source and test project, in ordinal path order.</summary>
    public static IReadOnlyList<ProjectFacts> Read(IRepositoryTree tree)
    {
        var packages = PackageVersions.Load(tree);
        var lineAMembers = ProjectFile.ReadLineAMembers(tree);
        var inheritedProperties = new Dictionary<string, XDocument?>(StringComparer.Ordinal);

        var files = tree.ProjectFiles().Select(path => ProjectFile.Load(tree, path)).ToArray();

        // Case-insensitive so an Include whose casing differs from the tracked path still resolves to the node, and
        // the edge records the node's own path rather than the Include's spelling of it.
        var byPath = files.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);

        return files.Select(file =>
        {
            var kind = RepoLayout.Kind(file.RelativePath);
            var domain = DomainGroup(file.Name);
            var packable = ProjectFile.IsPackable(tree, file, inheritedProperties);
            var internalEdges = InternalEdges(tree, file, byPath).ToArray();

            return new ProjectFacts(
                file.RelativePath,
                file.Name,
                kind,
                domain,
                SubDomain(file.Name, domain),
                Role(file.Name, kind),
                file.Property("TargetFramework"),
                packable,
                packable ? file.PackageIdentity : null,
                packable ? ProjectFile.LineOf(file.Name, lineAMembers) : null,
                [.. internalEdges, .. ExternalEdges(file, packages)])
            {
                PrivateReferences = PrivateReferences(file, internalEdges)
            };
        }).ToArray();
    }

    /// <summary>
    /// The project whose directory is the longest prefix of <paramref name="relativePath"/>, or null
    /// when the file sits outside every project.
    /// </summary>
    public static TProject? OwningProject<TProject>(
        IReadOnlyList<TProject> projects,
        string relativePath,
        Func<TProject, string> projectPath)
        where TProject : class =>
        projects
            .Select(project => (project, directory: Path.GetDirectoryName(projectPath(project))?.Replace('\\', '/') ?? string.Empty))
            .Where(candidate => relativePath.StartsWith(candidate.directory + "/", StringComparison.Ordinal))
            .OrderByDescending(candidate => candidate.directory.Length)
            .Select(candidate => candidate.project)
            .FirstOrDefault();

    /// <summary>The top-level grouping a project belongs to.</summary>
    public static string DomainGroup(string project)
    {
        if (project is "Elsa.Workbench.Host" or "Workbench") return "Elsa.Workbench";
        if (project.StartsWith("Test.", StringComparison.Ordinal)) return "Test";
        if (project.StartsWith("Elsa3.", StringComparison.Ordinal)) return "Elsa3";

        if (!project.StartsWith("Elsa.", StringComparison.Ordinal)) return "Other";

        // "Elsa.Workflows.Runtime.Core" groups under "Elsa.Workflows"; a bare "Elsa" keeps its single segment.
        var segments = project.Split('.');
        return segments.Length >= 2 ? $"{segments[0]}.{segments[1]}" : segments[0];
    }

    /// <summary>
    /// Every <c>ProjectReference</c>, resolved against the referencing project's directory, deduplicated by target.
    /// </summary>
    /// <remarks>
    /// A reference that cannot be resolved fails generation rather than being recorded under a guessed identity:
    /// publishing reads these edges, so a dangling one would be wrong versions rather than a stale document.
    /// A target outside the backend Essentials and Extensions roots (a tool or a sample) is still internal, but has no node.
    /// </remarks>
    private static IEnumerable<InternalEdge> InternalEdges(IRepositoryTree tree, ProjectFile file, IReadOnlyDictionary<string, ProjectFile> byPath) =>
        file.Items("ProjectReference")
            .Where(item => item.Attribute("Include") is not null)
            .Select(item =>
            {
                var include = item.Attribute("Include")!.Value;
                var isBuildOnly = string.Equals(item.Attribute("ReferenceOutputAssembly")?.Value, "false", StringComparison.OrdinalIgnoreCase);
                var target = ReferencedPath(file, include);
                if (byPath.TryGetValue(target, out var node))
                    return new InternalEdge(node.PackageIdentity, node.RelativePath) { IsBuildOnly = isBuildOnly };

                if (!tree.Exists(target))
                    throw new InvalidOperationException($"{file.RelativePath}: ProjectReference '{include}' names a project that does not exist ({target}).");

                return new InternalEdge(ProjectFile.Load(tree, target).PackageIdentity, target) { IsBuildOnly = isBuildOnly };
            })
            .DistinctBy(edge => edge.RelativePath, StringComparer.Ordinal)
            .OrderBy(edge => edge.RelativePath, StringComparer.Ordinal);

    /// <summary>A <c>ProjectReference</c>'s repo-relative target, resolved against the referencing project's directory.</summary>
    private static string ReferencedPath(ProjectFile file, string include)
    {
        if (include.Contains("$(", StringComparison.Ordinal))
            throw new InvalidOperationException($"{file.RelativePath}: ProjectReference '{include}' uses an MSBuild property, which the maps generator cannot resolve.");

        var separator = file.RelativePath.LastIndexOf('/');
        return RepositoryTreeReading.Resolve(separator < 0 ? string.Empty : file.RelativePath[..separator], include)
               ?? throw new InvalidOperationException($"{file.RelativePath}: ProjectReference '{include}' resolves outside the repository.");
    }

    /// <summary>
    /// The package ids of the <c>PackageReference</c> items, and of the projects the <c>ProjectReference</c> items name,
    /// that declare <c>PrivateAssets</c> suppressing every asset, as an attribute or as metadata: NuGet leaves out of the
    /// nuspec a pinned package the project reaches only through such references.
    /// </summary>
    private static HashSet<string> PrivateReferences(ProjectFile file, IReadOnlyList<InternalEdge> internalEdges)
    {
        var privateProjects = file.Items("ProjectReference").Where(SuppressesAllAssets)
            .Select(item => item.Attribute("Include")?.Value).OfType<string>()
            .Select(include => ReferencedPath(file, include))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return file.Items("PackageReference").Where(SuppressesAllAssets)
            .Select(item => item.Attribute("Include")?.Value).OfType<string>()
            .Concat(internalEdges.Where(edge => privateProjects.Contains(edge.RelativePath)).Select(edge => edge.Id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether an item's <c>PrivateAssets</c> is <c>all</c>, or lists every asset kind, as NuGet reads it. Nothing else
    /// keeps a pinned package out of the nuspec.
    /// </summary>
    private static bool SuppressesAllAssets(XElement item)
    {
        var value = item.Attribute("PrivateAssets")?.Value ?? item.Elements().LastOrDefault(metadata => metadata.Name.LocalName == "PrivateAssets")?.Value;
        var assets = (value ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return assets.Contains("all") || AllAssets.All(assets.Contains);
    }

    /// <summary>Every <c>PackageReference</c> with its resolved version, deduplicated and ordered by id then version.</summary>
    private static IEnumerable<ExternalEdge> ExternalEdges(ProjectFile file, PackageVersions packages) =>
        file.Items("PackageReference")
            .Select(item => (Id: item.Attribute("Include")?.Value ?? string.Empty,
                Inline: item.Attribute("VersionOverride")?.Value is { Length: > 0 } versionOverride ? versionOverride : item.Attribute("Version")?.Value ?? string.Empty))
            .Where(reference => reference.Id.Length > 0)
            .Select(reference => new ExternalEdge(reference.Id, packages.Resolve(reference.Id, reference.Inline, file.Name)))
            .Distinct()
            .OrderBy(edge => edge.Id, StringComparer.Ordinal)
            .ThenBy(edge => edge.Version, StringComparer.Ordinal);

    private static string SubDomain(string project, string domain)
    {
        if (domain is "Elsa.Workbench" or "Test" or "Elsa3" or "Other") return "-";

        var tail = project.StartsWith(domain, StringComparison.Ordinal) ? project[domain.Length..] : project;
        tail = tail.StartsWith('.') ? tail[1..] : tail;
        return tail.Length > 0 ? tail : "(root)";
    }

    private static string Role(string project, string kind)
    {
        if (kind == "test") return "test";
        if (project is "Elsa.Workbench.Host" or "Workbench") return "host";
        if (project.EndsWith(".Core", StringComparison.Ordinal)) return "contract";

        if (EndsWithAny(project, ".Strategies", ".Schedules", ".Libraries")) return "helper";
        if (EndsWithAny(project, ".Sqlite", ".EFCore", ".FileSystem", ".Jint", ".Liquid")) return "provider/implementation";

        return "feature/implementation";
    }

    private static bool EndsWithAny(string value, params string[] suffixes) =>
        suffixes.Any(suffix => value.EndsWith(suffix, StringComparison.Ordinal));
}
