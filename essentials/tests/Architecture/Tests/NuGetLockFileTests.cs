using System.Text.Json;
using System.Xml.Linq;
using Elsa.Maps.Projects;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

/// <summary>
/// NuGet lock files (#2122, docs/reference/nuget-lock-files.md): every project in <c>Elsa.Server.slnx</c> restores
/// against a committed <c>packages.lock.json</c>, and the dependency map's pinned-transitive edges, which the shared
/// project-graph scan reads from those files, still name exactly what pack writes into each nuspec.
/// </summary>
public sealed class NuGetLockFileTests
{
    private const string LockFileName = "packages.lock.json";

    /// <summary>Prototype trees with their own build and package files.</summary>
    private const string PrototypesDirectory = "prototypes/";

    /// <summary>
    /// CI restores in locked mode, which fails when a committed lock file no longer matches its project, but not when
    /// there is none: NuGet then writes one and carries on. A project added without its lock file would restore in CI
    /// resolved afresh while every restore step reads as locked, so its absence fails here instead. Two projects in one
    /// directory would share one lock file, and a lock file with no project beside it pins nothing. Under
    /// <c>prototypes/</c>, a standalone project can also commit a lock file beside its committed project file.
    /// </summary>
    [Fact]
    public void Every_solution_project_has_a_committed_lock_file_and_every_lock_file_a_solution_project()
    {
        var serverProjects = SolutionProjects("Elsa.Server.slnx");
        var studioProjects = SolutionProjects("studio/Elsa.Studio.slnx");
        var committedProjects = CommittedFiles("*.csproj");
        var violations = LockFileViolations(serverProjects, CommittedFiles($"*{LockFileName}"), committedProjects,
            studioProjects.Intersect(committedProjects, StringComparer.Ordinal));

        Assert.NotEmpty(serverProjects);
        Assert.NotEmpty(studioProjects);
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    /// <summary>
    /// A prototype restores against its own lock files from its own <c>Directory.Packages.props</c>, so its locked
    /// restores stay reproducible; the lock file passes while a project file sits beside it.
    /// </summary>
    [Fact]
    public void A_prototype_lock_file_beside_a_project_file_passes()
    {
        var violations = LockFileViolations(
            ["src/A/A.csproj"],
            ["src/A/packages.lock.json", "prototypes/model/sim/packages.lock.json"],
            ["prototypes/model/sim/Model.Sim.csproj"]);

        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    /// <summary>
    /// The prototype scope excuses only a lock file under <c>prototypes/</c> with a project file in the same directory:
    /// one whose project file sits elsewhere pins nothing. Outside <c>prototypes/</c>, a committed lock requires
    /// membership in a solution.
    /// </summary>
    [Fact]
    public void A_prototype_lock_file_with_no_project_file_beside_it_fails()
    {
        var violations = LockFileViolations(
            ["src/A/A.csproj"],
            ["src/A/packages.lock.json", "prototypes/model/old/packages.lock.json", "docs/repro/packages.lock.json"],
            ["prototypes/model/sim/Model.Sim.csproj", "docs/repro/Repro.csproj"]);

        Assert.Equal(
            [
                $"docs/repro/{LockFileName} sits beside no project in either solution",
                $"prototypes/model/old/{LockFileName} sits beside no project file",
            ],
            violations.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Studio_solution_membership_allows_a_lock_file_without_requiring_one()
    {
        var violations = LockFileViolations(
            ["src/A/A.csproj"],
            ["src/A/packages.lock.json", "extensions/A/packages.lock.json", "extensions/A/backup-packages.lock.json",
                "extensions/orphan/packages.lock.json"],
            [],
            ["extensions/A/Studio.csproj", "studio/B/Studio.csproj"]);

        Assert.Equal(
            [
                $"extensions/A/backup-{LockFileName} sits beside no project in either solution",
                $"extensions/orphan/{LockFileName} sits beside no project in either solution",
            ],
            violations.Order(StringComparer.Ordinal));
    }

    private static string[] SolutionProjects(string solutionPath)
    {
        var solution = Path.Join(RepoRoot, solutionPath);
        var directory = Path.GetDirectoryName(solution)!;
        return XDocument.Load(solution).Descendants("Project")
            .Select(project => project.Attribute("Path")!.Value.Replace('\\', '/'))
            .Select(project => Path.GetRelativePath(RepoRoot, Path.Join(directory, project)).Replace('\\', '/'))
            .ToArray();
    }

    /// <summary>
    /// Require a lock file for each server project. A committed lock may also belong to a Studio solution project
    /// or to a standalone prototype. Reject locks with no owner and projects sharing a lock path.
    /// </summary>
    private static string[] LockFileViolations(IReadOnlyCollection<string> serverProjects, IEnumerable<string> committedLockFiles,
        IEnumerable<string> committedProjectFiles, IEnumerable<string>? studioProjects = null)
    {
        var committed = committedLockFiles.ToHashSet(StringComparer.Ordinal);
        var projectDirectories = serverProjects.Concat(studioProjects ?? [])
            .Concat(committedProjectFiles.Where(project => project.StartsWith(PrototypesDirectory, StringComparison.Ordinal)))
            .Distinct(StringComparer.Ordinal)
            .ToLookup(DirectoryOf, StringComparer.Ordinal);
        var expectedLockFiles = projectDirectories.Select(directory => directory.Key + LockFileName).ToHashSet(StringComparer.Ordinal);

        return projectDirectories.Where(directory => directory.Count() > 1)
            .Select(directory => $"{string.Join(" and ", directory)} share {directory.Key}{LockFileName}; give one its own NuGetLockFilePath")
            .Concat(serverProjects.Where(project => !committed.Contains(DirectoryOf(project) + LockFileName))
                .Select(project => $"{project} has no committed {DirectoryOf(project)}{LockFileName}; restore, then commit it"))
            .Concat(committed.Where(lockFile => !expectedLockFiles.Contains(lockFile))
                .Select(lockFile => lockFile.StartsWith(PrototypesDirectory, StringComparison.Ordinal)
                    ? $"{lockFile} sits beside no project file"
                    : $"{lockFile} sits beside no project in either solution"))
            .ToArray();
    }

    /// <summary>The committed files a git pathspec matches, repo-relative.</summary>
    private static string[] CommittedFiles(string pathspec)
    {
        var (exitCode, output) = ChildProcess.Run("git", ["-c", "core.fsmonitor=false", "ls-files", "-z", "--", pathspec], RepoRoot);
        Assert.True(exitCode == 0, $"git ls-files failed with exit {exitCode}:\n{output}");
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// The project-graph scan reads a packable project's pinned-transitive edges from its lock file, but
    /// pack writes the nuspec from restore's <c>centralTransitiveDependencyGroups</c>. The two lists differ wherever a
    /// pinned package is reached only through a <c>PrivateAssets="all"</c> reference, which the scan reads from the
    /// project file to bridge. A reading that drifted from NuGet's would derive the same wrong dataset the versioning
    /// calculator reads, and nothing else would notice, so this holds every edge to NuGet's own list, from the restore
    /// CI runs before this suite.
    /// </summary>
    [Fact]
    public void Every_packable_nodes_pinned_transitive_edges_are_the_packages_restore_lists_for_its_nuspec()
    {
        using var map = JsonDocument.Parse(DependencyMapJson.Serialize(RepoContext.Discover(RepoRoot)));
        var packable = map.RootElement.GetProperty("nodes").EnumerateArray().Where(node => node.GetProperty("packable").GetBoolean()).ToArray();

        var violations = packable
            .Select(node => (
                Path: node.GetProperty("path").GetString()!,
                Recorded: node.GetProperty("edges").EnumerateArray()
                    .Where(edge => edge.GetProperty("type").GetString() == "pinned-transitive")
                    .Select(edge => $"{edge.GetProperty("id").GetString()} {edge.GetProperty("version").GetString()}")
                    .Order(StringComparer.Ordinal)
                    .ToArray()))
            .Select(node => (node.Path, node.Recorded, Restored: RestoredPins(node.Path)))
            .Where(node => !node.Recorded.SequenceEqual(node.Restored))
            .Select(node => $"{node.Path}: the map records [{string.Join(", ", node.Recorded)}], restore lists [{string.Join(", ", node.Restored)}]")
            .ToArray();

        Assert.NotEmpty(packable);
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    /// <summary>Each package restore lists for pack beyond the project's direct dependencies, with the version its range starts at.</summary>
    private static string[] RestoredPins(string projectPath)
    {
        var assets = Path.Join(RepoRoot, DirectoryOf(projectPath), "obj", "project.assets.json");
        if (!File.Exists(assets))
            throw new InvalidOperationException(
                $"{projectPath} has no restore output ({assets}). Restore first: bash tools/architecture/restore-ci-project-graph.sh");

        using var document = JsonDocument.Parse(File.ReadAllBytes(assets));
        return document.RootElement.TryGetProperty("centralTransitiveDependencyGroups", out var groups)
            ? groups.EnumerateObject().SelectMany(group => group.Value.EnumerateObject())
                .Select(package => (package.Name, Range: package.Value.GetProperty("version").GetString()!))
                .Select(package => $"{package.Name} {(package.Range.StartsWith('[') && package.Range.EndsWith(", )", StringComparison.Ordinal) ? package.Range[1..^3] : package.Range)}")
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray()
            : [];
    }

    /// <summary>A repo-relative project path's directory, with its trailing slash.</summary>
    private static string DirectoryOf(string projectPath) => projectPath[..(projectPath.LastIndexOf('/') + 1)];
}
