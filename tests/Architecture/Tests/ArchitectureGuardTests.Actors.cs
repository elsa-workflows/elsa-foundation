using System.Text.Json;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

public sealed partial class ArchitectureGuardTests
{
    [Fact]
    public void The_counter_references_only_actor_contracts()
    {
        var counter = ActorProject("tests/Counter/Elsa.Actors.Counter.csproj");
        var core = ActorProject("src/Core/Elsa.Actors.Core.csproj");

        Assert.Equal(core, Assert.Single(ProjectReferences(counter)));
        Assert.Empty(PackageReferences(counter));
        Assert.Empty(ReachableProjects(core));
    }

    [Theory]
    [InlineData("engine/src/Core/Elsa.Workflows.Engine.Core.csproj")]
    [InlineData("engine/src/Model/Elsa.Workflows.Engine.Model.csproj")]
    public void Execution_models_compile_without_the_built_in_actor_runtime(string relativePath)
    {
        var project = ProjectInfo.From(RepoRoot, Path.Join(RepoRoot, relativePath));
        Assert.DoesNotContain(ActorProject("src/Actors/Elsa.Actors.csproj"), ReachableProjects(project));
        foreach (var intermediate in new[] { "obj", "obj/ef-guard/Debug" })
        {
            var path = Path.Join(Path.GetDirectoryName(project.FullPath), intermediate, "project.assets.json");
            using var assets = JsonDocument.Parse(File.ReadAllBytes(path));
            Assert.DoesNotContain(assets.RootElement.GetProperty("libraries").EnumerateObject(), entry =>
                entry.Name.StartsWith("Elsa.Actors/", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Theory]
    [InlineData("obj")]
    [InlineData("obj/ef-guard/Debug")]
    public void The_restored_actor_graphs_are_independent_of_workflows(string intermediate)
    {
        var counter = ActorProject("tests/Counter/Elsa.Actors.Counter.csproj");
        var core = ActorProject("src/Core/Elsa.Actors.Core.csproj");
        var runtime = ActorProject("src/Actors/Elsa.Actors.csproj");
        var hosting = ActorProject("src/Hosting/Elsa.Actors.Hosting.csproj");
        var testing = ActorProject("tests/Testing/Elsa.Actors.Testing.csproj");
        foreach (var project in new[] { counter, core, runtime, hosting, testing })
        {
            // NuGet lists direct and transitive projects and packages, including private build dependencies.
            var path = Path.Join(Path.GetDirectoryName(project.FullPath), intermediate, "project.assets.json");
            using var assets = JsonDocument.Parse(File.ReadAllBytes(path));
            var libraries = assets.RootElement.GetProperty("libraries");
            Assert.DoesNotContain(libraries.EnumerateObject(), entry =>
                entry.Name.StartsWith("Elsa.Workflows.", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(libraries.EnumerateObject(), entry =>
                entry.Name.StartsWith("Elsa.Actors.Testing/", StringComparison.OrdinalIgnoreCase));
            if (project == counter)
            {
                var only = Assert.Single(libraries.EnumerateObject());
                Assert.Equal(core.Name, only.Name.Split('/')[0]);
                Assert.Equal("project", only.Value.GetProperty("type").GetString());
            }
        }
    }

    [Fact]
    public void The_test_scope_issuer_is_outside_production()
    {
        var issuer = ActorProject("tests/Testing/Elsa.Actors.Testing.csproj");
        var production = ProjectFiles().Where(p => ModuleRoots.IsProductionPath(p.RelativePath));
        Assert.DoesNotContain(production, project => ProjectReferences(project).Contains(issuer));
        var engine = ProjectInfo.From(RepoRoot, Path.Join(RepoRoot, "engine/src/Hosting/Elsa.Workflows.Engine.Hosting.csproj"));
        Assert.DoesNotContain(issuer, ReachableProjects(engine));
    }

    private static ProjectInfo ActorProject(string relativePath) =>
        ProjectInfo.From(RepoRoot, Path.Join(RepoRoot, "foundation/Actors", relativePath));
}
