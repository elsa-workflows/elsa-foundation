using System.Xml.Linq;
using Xunit;

namespace Elsa.Architecture.Boundaries.Tests;

/// <summary>
/// Holds the top folders to ADR 0103: <c>foundation</c>, <c>engine</c>, <c>modules</c>, <c>hosts</c>, where a folder
/// references only itself and the ones before it, and a module uses another module through its <c>.Core</c> project.
/// </summary>
/// <remarks>
/// It reads the <c>ProjectReference</c> items of the production projects, not compiled assemblies, so this suite needs no
/// reference to any of them and also runs in the solution filter without the optional modules. Test projects may cross
/// every boundary.
/// </remarks>
public sealed class FolderBoundaryTests
{
    private static readonly string[] Layers = ["foundation", "engine", "modules", "hosts"];

    /// <summary>Reviewed references from a module to another module's implementation, each with its reason.</summary>
    private static readonly (string From, string To)[] ReviewedReferences =
    [
        // Connection activities and connectors call HTTP services through the shared HTTP activities.
        ("Elsa.Connections.Workflows", "Elsa.Activities.Http"),
        ("Elsa.Integrations.Connectors.Microsoft365", "Elsa.Activities.Http"),
        ("Elsa.Integrations.Connectors.OAuth2", "Elsa.Activities.Http"),
        ("Elsa.Integrations.Connectors.Slack", "Elsa.Activities.Http"),
        ("Elsa.Integrations.Sdk", "Elsa.Activities.Http"),
        // The generator runs in the compiler of a connector, never in an app. A copy in the SDK's own package would run twice in a project that also uses Elsa.Hosting.
        ("Elsa.Integrations.Sdk", "Elsa.Workflows.Design.CodeGeneration"),
        // OAuth2 also uses the built-in connection services.
        ("Elsa.Integrations.Connectors.OAuth2", "Elsa.Connections"),
        ("Elsa.Workflows.Design.Reconciliation.Git", "Elsa.Workflows.Design.Reconciliation"),
        // Both telemetry stores share one retention implementation.
        ("Elsa.Diagnostics.OpenTelemetry.Persistence.EntityFrameworkCore", "Elsa.Diagnostics.Persistence"),
        ("Elsa.Diagnostics.StructuredLogs.Persistence.EntityFrameworkCore", "Elsa.Diagnostics.Persistence"),
        // These stores read or write the design tables in the same transaction or query.
        ("Elsa.Workflows.Dashboard.Persistence.EntityFrameworkCore", "Elsa.Workflows.Design.Persistence.EntityFrameworkCore"),
        ("Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore", "Elsa.Activities.Design.Persistence.EntityFrameworkCore"),
        ("Elsa3.Activities.Design.Import.Persistence.EntityFrameworkCore", "Elsa.Activities.Design.Persistence.EntityFrameworkCore"),
        ("Elsa3.Activities.Design.Import.Persistence.EntityFrameworkCore", "Elsa.Workflows.Design.Persistence.EntityFrameworkCore"),
        // The conversion from Elsa 3 publishes what it imports, and writes the files that Elsa 4 reads.
        ("Elsa3.Activities.Design.Import.Publishing", "Elsa.Workflows.Publishing.Api"),
        ("Elsa3.Activities.Design.Import.Reconciliation", "Elsa.Workflows.Publishing.Api"),
        ("Elsa3.Migration.Tooling", "Elsa.Activities.Design.Reconciliation.Json"),
        ("Elsa3.Migration.Tooling", "Elsa.Workflows.Design.Reconciliation.Json"),
    ];

    private static readonly string RepoRoot = FindRepoRoot();

    private static readonly Project[] Projects = ReadProjects();

    [Fact]
    public void A_folder_references_only_itself_and_the_folders_before_it()
    {
        var wrong = References()
            .Where(reference => Array.IndexOf(Layers, reference.To.Layer) > Array.IndexOf(Layers, reference.From.Layer))
            .Select(reference => $"{reference.From.Layer}: {reference.From.Name} -> {reference.To.Layer}: {reference.To.Name}");

        AssertNone("These references point from a lower folder to a higher one. Move the project, or put a contract in the lower folder:", wrong);
    }

    [Fact]
    public void Production_code_references_only_production_projects()
    {
        var known = Projects.Select(project => project.Path).ToHashSet(StringComparer.Ordinal);
        var wrong = Projects.SelectMany(project => project.References.Where(path => !known.Contains(path))
            .Select(path => $"{project.Name} -> {Path.GetRelativePath(RepoRoot, path)}"));

        AssertNone("These references leave the src folders of foundation, engine, modules and hosts:", wrong);
    }

    [Fact]
    public void A_module_uses_another_module_through_its_Core()
    {
        var wrong = ModuleReferences().Except(ReviewedReferences).Select(reference => $"{reference.From} -> {reference.To}");

        AssertNone("Reference the other module's .Core, or add the reference to ReviewedReferences with its reason:", wrong);
    }

    [Fact]
    public void Nothing_depends_on_paced_calls()
    {
        var wrong = References().Where(reference => reference.To.Module == "PacedCalls" && reference.From.Module != "PacedCalls")
            .Select(reference => $"{reference.From.Name} -> {reference.To.Name}");

        AssertNone("A host chooses this preview module itself, so nothing may bring it along:", wrong);
    }

    [Fact]
    public void Every_reviewed_reference_still_exists() =>
        AssertNone("Remove these from ReviewedReferences:", ReviewedReferences.Except(ModuleReferences()).Select(reference => $"{reference.From} -> {reference.To}"));

    [Fact]
    public void Every_folder_has_projects() =>
        Assert.All(Layers, layer => Assert.Contains(Projects, project => project.Layer == layer));

    private static IEnumerable<(string From, string To)> ModuleReferences() =>
        from reference in References()
        where reference.From.Layer == "modules" && reference.To.Layer == "modules"
        where reference.From.Module != reference.To.Module && !reference.To.Name.EndsWith(".Core", StringComparison.Ordinal)
        select (reference.From.Name, reference.To.Name);

    private static IEnumerable<(Project From, Project To)> References()
    {
        var byPath = Projects.ToDictionary(project => project.Path, StringComparer.Ordinal);
        return Projects.SelectMany(project => project.References.Where(byPath.ContainsKey).Select(path => (project, byPath[path])));
    }

    private static Project[] ReadProjects() =>
    [
        .. from layer in Layers
           from path in Directory.EnumerateFiles(Path.Join(RepoRoot, layer), "*.csproj", SearchOption.AllDirectories)
           let segments = Path.GetRelativePath(RepoRoot, path).Split(Path.DirectorySeparatorChar)
           let source = layer is "engine" or "hosts" ? segments[1] : segments[2]
           where source == "src"
           select new Project(Path.GetFileNameWithoutExtension(path), path, layer, segments[1], ReadReferences(path))
    ];

    private static string[] ReadReferences(string project) =>
    [
        .. XDocument.Load(project).Descendants("ProjectReference")
            .Select(reference => reference.Attribute("Include")!.Value.Replace('\\', Path.DirectorySeparatorChar))
            .Select(include => Path.GetFullPath(include, Path.GetDirectoryName(project)!))
    ];

    private static void AssertNone(string message, IEnumerable<string> wrong)
    {
        var lines = wrong.Order(StringComparer.Ordinal).ToArray();
        Assert.True(lines.Length == 0, message + Environment.NewLine + string.Join(Environment.NewLine, lines));
    }

    private static string FindRepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Join(directory.FullName, "Elsa.Server.slnx")))
                return directory.FullName;
        throw new DirectoryNotFoundException("Could not find repository root.");
    }

    private sealed record Project(string Name, string Path, string Layer, string Module, string[] References);
}
