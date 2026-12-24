using System.Xml.Linq;
using Xunit;

namespace Elsa.Architecture.ExtensionBoundary.Tests;

/// <summary>
/// Issue #1815 splits the tree into required modules under <c>essentials/src/</c> and optional backend
/// modules under <c>extensions/&lt;capability&gt;/src/</c>. Studio projects under each extension's
/// <c>studio/</c> sibling are a separate product and stay outside this backend boundary, so
/// this guard fails when core reaches into an extension, and when one extension reaches into another
/// without that edge having been declared.
/// </summary>
/// <remarks>
/// It reads <c>ProjectReference</c> includes out of the <c>.csproj</c> files themselves rather than
/// inspecting compiled assemblies. That keeps the suite reference-free, which is what lets it live
/// inside the core-only solution filter, and it means a violation is named at its source line rather
/// than inferred from a load failure.
/// <para>
/// Transitivity needs no separate check: if no core project references an extension directly, and no
/// extension is part of core, then no path from core to an extension exists at all.
/// </para>
/// <para>
/// Only production projects are examined. Test projects legitimately cross the boundary in both
/// directions, and <c>Elsa.Architecture.Tests</c> in particular references several optional modules
/// on purpose.
/// </para>
/// </remarks>
public sealed class ExtensionBoundaryTests
{
    private const string ExtensionsRoot = "extensions";
    private const string CoreRoot = "essentials/src";

    /// <summary>
    /// Deployable hosts, which compose modules rather than being one.
    /// </summary>
    /// <remarks>
    /// A host's whole job is to compose the modules an operator wants, optional ones included, so a host
    /// referencing an extension is the design working rather than a boundary breach. <c>Elsa.Workbench</c>
    /// references the Agent bucket for exactly that reason. Hosts sit in their own root beside the two
    /// module roots, so they fall outside this check by construction; what still needs asserting is that
    /// nothing else hides there, which <see cref="Excluded_hosts_are_deployable_hosts_not_libraries"/> does.
    /// </remarks>
    private const string HostRoot = "server/apps";

    /// <summary>
    /// Extension-to-extension edges that have been reviewed and accepted, as
    /// <c>referencing project -> referenced project</c>.
    /// </summary>
    /// <remarks>
    /// Each entry records why the dependency crosses capability buckets.
    /// </remarks>
    private static readonly (string From, string To)[] DeclaredExtensionEdges =
    [
        // Weaver and the Acme example contribute to saved dashboard contracts.
        ("Elsa.Weaver.Dashboard", "Elsa.Studio.Dashboard.Core"),
        ("Acme.Processing", "Elsa.Studio.Dashboard.Core"),
        // Agent and ETL use the shared service connection contracts.
        ("Elsa.Agent.Api", "Elsa.Connections.Core"),
        ("Elsa.Agent.Connections", "Elsa.Connections.Core"),
        ("Elsa.Etl.Runtime", "Elsa.Connections.Core"),
        // Connector providers register and resolve connections. OAuth2 also uses the built-in connection services.
        ("Elsa.Integrations.Connectors.Microsoft365", "Elsa.Connections.Core"),
        ("Elsa.Integrations.Connectors.OAuth2", "Elsa.Connections"),
        ("Elsa.Integrations.Connectors.OAuth2", "Elsa.Connections.Core"),
        ("Elsa.Integrations.Connectors.Slack", "Elsa.Connections.Core"),
        // Extension Builder uses the same Git client as workflow design reconciliation.
        ("Elsa.ExtensionBuilder.Api", "Elsa.Git"),
        // Connection activities and connectors use the shared HTTP activities.
        ("Elsa.Connections.Workflows", "Elsa.Activities.Http"),
        ("Elsa.Integrations.Connectors.Microsoft365", "Elsa.Activities.Http"),
        ("Elsa.Integrations.Connectors.OAuth2", "Elsa.Activities.Http"),
        ("Elsa.Integrations.Connectors.Slack", "Elsa.Activities.Http"),
        ("Elsa.Integrations.Sdk", "Elsa.Activities.Http"),
        // These capabilities resolve stored credentials through the Secrets contracts.
        ("Elsa.Agent", "Elsa.Secrets.Core"),
        ("Elsa.Connections", "Elsa.Secrets.Core"),
        ("Elsa.Foundation.Identity.ExternalAuthentication.Core", "Elsa.Secrets.Core"),
        ("Elsa.Integrations.Connectors.OAuth2", "Elsa.Secrets.Core"),
        ("Elsa.Integrations.Sdk", "Elsa.Secrets.Core"),
        ("Elsa.Weaver.Persistence.EntityFrameworkCore", "Elsa.Secrets.Core"),
        // An app that embeds Elsa publishes its workflows in a startup task.
        ("Elsa.Hosting", "Elsa.Tasks"),
        // The two EF adapters reuse diagnostics retention infrastructure, which uses both telemetry contracts.
        ("Elsa.Diagnostics.OpenTelemetry.Persistence.EntityFrameworkCore", "Elsa.Diagnostics.Persistence"),
        ("Elsa.Diagnostics.StructuredLogs.Persistence.EntityFrameworkCore", "Elsa.Diagnostics.Persistence"),
        ("Elsa.Diagnostics.Persistence", "Elsa.Diagnostics.OpenTelemetry.Core"),
        ("Elsa.Diagnostics.Persistence", "Elsa.Diagnostics.StructuredLogs.Core"),
    ];

    private static readonly string RepoRoot = FindRepoRoot();

    [Fact]
    public void Core_projects_never_reference_an_extension()
    {
        var offenders = ReadModuleProjects()
            .Where(project => !project.IsExtension)
            .SelectMany(project => project.References
                .Where(reference => IsUnder(reference.Path, ExtensionsRoot))
                .Select(reference => $"{project.Name} -> {reference.Name} ({reference.Path})"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(offenders.Length == 0, Report(
            "Core projects reference an extension. Core must not depend on an optional module: either the "
            + "referenced project belongs in core, or the dependency belongs behind a contract core already owns.",
            offenders));
    }

    [Fact]
    public void Extension_to_extension_references_are_declared()
    {
        var declared = DeclaredExtensionEdges.ToHashSet();

        var offenders = ReadModuleProjects()
            .Where(project => project.IsExtension)
            .SelectMany(project => project.References
                .Where(reference => IsUnder(reference.Path, ExtensionsRoot))
                .Where(reference => !string.Equals(reference.Bucket, project.Bucket, StringComparison.Ordinal))
                .Where(reference => !declared.Contains((project.Name, reference.Name)))
                .Select(reference => $"{project.Name} [{project.Bucket}] -> {reference.Name} [{reference.Bucket}]"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(offenders.Length == 0, Report(
            "Undeclared extension-to-extension references. Add the edge to DeclaredExtensionEdges with a "
            + "comment justifying it, or move the projects into the same extension bucket.",
            offenders));
    }

    /// <summary>
    /// Without this, both guards above would pass vacuously the day someone moves every optional module
    /// back under <c>src/</c>: no extensions means no edges to find.
    /// </summary>
    [Fact]
    public void Extensions_root_exists_and_documents_itself()
    {
        var root = Path.Join(RepoRoot, ExtensionsRoot);

        Assert.True(Directory.Exists(root), $"'{ExtensionsRoot}/' is missing. The boundary guards cannot mean anything without it.");
        Assert.True(File.Exists(Path.Join(root, "README.md")), $"'{ExtensionsRoot}/README.md' is missing; it carries the layout rules.");

        var backendProjects = BackendExtensionProjectPaths().ToArray();
        var studioProjects = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(path => Relative(path).Contains("/studio/", StringComparison.Ordinal))
            .ToArray();
        var guardedExtensions = ReadModuleProjects().Where(project => project.IsExtension).Select(project => project.Path).ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(backendProjects);
        Assert.NotEmpty(studioProjects);
        Assert.True(backendProjects.All(path => guardedExtensions.Contains(Relative(path))),
            "Every extension backend project must be covered by the boundary scan.");
        Assert.DoesNotContain(guardedExtensions, path => path.Contains("/studio/", StringComparison.Ordinal));
    }

    /// <summary>
    /// Every declared edge must still exist. A stale entry would keep permitting an edge nobody has, and
    /// would quietly pre-authorize its reintroduction.
    /// </summary>
    [Fact]
    public void Declared_extension_edges_are_all_still_present()
    {
        var actual = ReadModuleProjects()
            .Where(project => project.IsExtension)
            .SelectMany(project => project.References.Select(reference => (project.Name, reference.Name)))
            .ToHashSet();

        var stale = DeclaredExtensionEdges
            .Where(edge => !actual.Contains(edge))
            .Select(edge => $"{edge.From} -> {edge.To}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(stale.Length == 0, Report("Declared extension edges that no longer exist; remove them.", stale));
    }

    /// <summary>
    /// The host exclusion must stay narrow: it exempts composition roots, not anything parked under
    /// <c>src/Apps</c>. A packable library there would inherit the exemption and could reference an
    /// extension unchallenged, so every excluded project must be a non-packable deployable host.
    /// </summary>
    [Fact]
    public void Excluded_hosts_are_deployable_hosts_not_libraries()
    {
        var hostRoot = Path.Join(RepoRoot, HostRoot);
        Assert.True(Directory.Exists(hostRoot), $"'{HostRoot}' is missing; the host exclusion no longer describes the tree.");

        var packable = Directory.EnumerateFiles(hostRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !XDocument.Load(path)
                .Descendants()
                .Any(element => element.Name.LocalName == "IsPackable" &&
                                string.Equals(element.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase)))
            .Select(Relative)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(packable.Length == 0, Report(
            "These projects sit under the host root and are exempt from the core-to-extension check, but they "
            + "are packable libraries rather than deployable hosts. Move them, or mark them IsPackable=false.",
            packable));
    }

    private static IReadOnlyList<ModuleProject> ReadModuleProjects()
    {
        var projects = new List<ModuleProject>();

        var roots = new[] { CoreRoot }
            .Concat(BackendExtensionRoots())
            .ToArray();
        foreach (var root in roots)
        {
            var absoluteRoot = Path.Join(RepoRoot, root);
            if (!Directory.Exists(absoluteRoot)) continue;

            foreach (var absolutePath in Directory.EnumerateFiles(absoluteRoot, "*.csproj", SearchOption.AllDirectories))
            {
                var path = Relative(absolutePath);
                if (IsTestPath(path) || IsHostPath(path) || IsStudioPath(path)) continue;

                projects.Add(new ModuleProject(
                    Path.GetFileNameWithoutExtension(path),
                    path,
                    IsUnder(path, ExtensionsRoot),
                    Bucket(path),
                    ReadReferences(absolutePath)));
            }
        }

        return projects;
    }

    private static IEnumerable<string> BackendExtensionRoots() =>
        Directory.Exists(Path.Join(RepoRoot, ExtensionsRoot))
            ? Directory.EnumerateDirectories(Path.Join(RepoRoot, ExtensionsRoot))
                .Select(extension => Path.Join(ExtensionsRoot, Path.GetFileName(extension), "src"))
                .Where(root => Directory.Exists(Path.Join(RepoRoot, root)))
            : [];

    private static IEnumerable<string> BackendExtensionProjectPaths() =>
        BackendExtensionRoots().SelectMany(root => Directory.EnumerateFiles(Path.Join(RepoRoot, root), "*.csproj", SearchOption.AllDirectories));

    private static IReadOnlyList<ProjectReference> ReadReferences(string absoluteProjectPath)
    {
        var directory = Path.GetDirectoryName(absoluteProjectPath)!;

        return XDocument.Load(absoluteProjectPath)
            .Descendants()
            .Where(element => element.Name.LocalName == "ProjectReference")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(include => Path.GetFullPath(include!.Replace('\\', Path.DirectorySeparatorChar), directory))
            .Select(Relative)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => new ProjectReference(Path.GetFileNameWithoutExtension(path), path, Bucket(path)))
            .Order()
            .ToArray();
    }

    /// <summary>The extension a path belongs to, i.e. the segment right under <c>extensions/</c>.</summary>
    /// <remarks>
    /// Taken relative to the root rather than by a fixed segment index: the root gained a segment when
    /// extensions moved under <c>src/</c>, and an index would have silently started returning
    /// <c>"extensions"</c> as every project's bucket, making every cross-bucket edge look same-bucket.
    /// </remarks>
    private static string Bucket(string relativePath) =>
        IsUnder(relativePath, ExtensionsRoot) &&
        relativePath[(ExtensionsRoot.Length + 1)..].Split('/') is { Length: > 1 } segments
            ? segments[0]
            : string.Empty;

    private static bool IsUnder(string relativePath, string root) =>
        relativePath.StartsWith(root + "/", StringComparison.Ordinal);

    private static bool IsHostPath(string relativePath) =>
        relativePath.StartsWith(HostRoot + "/", StringComparison.Ordinal);

    private static bool IsTestPath(string relativePath) =>
        relativePath.Contains("/tests/", StringComparison.Ordinal);

    private static bool IsStudioPath(string relativePath) =>
        relativePath.Contains("/studio/", StringComparison.Ordinal);

    private static string Relative(string absolutePath) =>
        Path.GetRelativePath(RepoRoot, absolutePath).Replace('\\', '/');

    private static string Report(string headline, IReadOnlyList<string> offenders) =>
        offenders.Count == 0
            ? string.Empty
            : $"{headline}{Environment.NewLine}{Environment.NewLine}"
              + string.Join(Environment.NewLine, offenders.Select(offender => "  " + offender));

    private static string FindRepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Join(directory.FullName, "Elsa.Server.slnx")))
                return directory.FullName;
        throw new DirectoryNotFoundException("Could not find repository root.");
    }

    private sealed record ModuleProject(
        string Name,
        string Path,
        bool IsExtension,
        string Bucket,
        IReadOnlyList<ProjectReference> References);

    private sealed record ProjectReference(string Name, string Path, string Bucket) : IComparable<ProjectReference>
    {
        public int CompareTo(ProjectReference? other) => string.CompareOrdinal(Path, other?.Path);
    }
}
