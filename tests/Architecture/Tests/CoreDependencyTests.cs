using System.Text.Json.Nodes;
using Xunit;

namespace Elsa.Architecture.Tests;

public sealed class CoreDependencyTests
{
    private const string Project = "modules/Sample/src/Core/Elsa.Sample.Core.csproj";
    private const string Web = "Microsoft.AspNetCore.App";
    private const string Root = Project + " [net10.0]";

    [Fact]
    public void An_implicit_web_framework_is_visible_without_reading_project_source()
    {
        var assets = RestoredCore();
        assets["project"]!["frameworks"]!["net10.0"]!["frameworkReferences"]![Web] = new JsonObject();
        Assert.Equal([Root + " -> " + Web], CoreDependencyGraph.ReadPaths(Project, assets));
    }

    [Fact]
    public void Two_helpers_reaching_the_same_forbidden_dependency_keep_both_paths()
    {
        var assets = RestoredCore();
        foreach (var name in new[] { "Orders.Core", "Returns.Core" })
        {
            assets["project"]!["restore"]!["frameworks"]!["net10.0"]!["projectReferences"]![name + ".csproj"] =
                new JsonObject { ["projectPath"] = name + ".csproj" };
            assets["targets"]!["net10.0"]![name + "/1.0"] = JsonNode.Parse("""
                {"type":"project","dependencies":{"Shared.Core":"1.0"}}
                """);
        }

        assets["targets"]!["net10.0"]!["Shared.Core/1.0"] = JsonNode.Parse("""
            {"type":"project","frameworkReferences":["Microsoft.AspNetCore.App"]}
            """);
        Assert.Equal([Root + " -> Orders.Core -> Shared.Core -> " + Web, Root + " -> Returns.Core -> Shared.Core -> " + Web],
            CoreDependencyGraph.ReadPaths(Project, assets));
    }

    [Fact]
    public void Runtime_specific_targets_are_checked_even_when_the_portable_target_is_clean()
    {
        var assets = RestoredCore();
        var targets = assets["targets"]!;
        var platform = targets["net10.0"]!.DeepClone();
        platform["Microsoft.Extensions.Logging.Abstractions/1.0"]!["frameworkReferences"] = new JsonArray(Web);
        targets["net10.0/linux-x64"] = platform;
        Assert.Equal([Project + " [net10.0/linux-x64] -> Microsoft.Extensions.Logging.Abstractions -> " + Web],
            CoreDependencyGraph.ReadPaths(Project, assets));
    }

    [Fact]
    public void A_provider_project_is_rejected_even_when_no_types_are_used()
    {
        var assets = RestoredCore();
        const string provider = "Example.EFCore.Core";
        var file = provider + ".csproj";
        assets["project"]!["restore"]!["frameworks"]!["net10.0"]!["projectReferences"]![file] =
            new JsonObject { ["projectPath"] = file };
        assets["targets"]!["net10.0"]![provider + "/1.0"] = new JsonObject { ["type"] = "project" };

        Assert.Equal([Root + " -> " + provider], CoreDependencyGraph.ReadPaths(Project, assets));
        Assert.False(CoreDependencyGraph.AllowsProject(provider));
    }

    [Fact]
    public void An_implementation_project_is_visible_through_an_intrinsic_core_reference()
    {
        var assets = RestoredCore();
        var target = assets["targets"]!["net10.0"]!;
        assets["project"]!["restore"]!["frameworks"]!["net10.0"]!["projectReferences"]!["Helper.Core.csproj"] =
            new JsonObject { ["projectPath"] = "Helper.Core.csproj" };
        target["Helper.Core/1.0"] = JsonNode.Parse("""
            {"type":"project","dependencies":{"Helper.Api":"1.0"}}
            """);
        target["Helper.Api/1.0"] = new JsonObject { ["type"] = "project" };
        Assert.Equal([Root + " -> Helper.Core -> Helper.Api"], CoreDependencyGraph.ReadPaths(Project, assets));
    }

    [Theory]
    [InlineData("Example.Abstractions")]
    [InlineData("CShells.Abstractions")]
    [InlineData("Microsoft.AspNetCore.Authorization")]
    [InlineData("Microsoft.EntityFrameworkCore.Abstractions")]
    [InlineData("Microsoft.Data.Sqlite")]
    public void An_abstraction_cannot_conceal_a_host_or_database_dependency(string package)
    {
        var assets = RestoredCore();
        var target = assets["targets"]!["net10.0"]!;
        target["Microsoft.Extensions.Logging.Abstractions/1.0"]!["dependencies"] = new JsonObject { [package] = "1.0" };
        target[package + "/1.0"] = new JsonObject { ["type"] = "package" };
        Assert.Equal([Root + " -> Microsoft.Extensions.Logging.Abstractions -> " + package], CoreDependencyGraph.ReadPaths(Project, assets));
    }

    [Theory]
    [InlineData("runtime", "lib/net10.0/Example.EFCore.Core.dll")]
    [InlineData("runtime", "lib/net10.0/Elsa.Primitives.dll")]
    [InlineData("runtimeTargets", "runtimes/linux-x64/lib/net10.0/Example.Scheduler.Core.dll")]
    [InlineData("runtime", "lib/net10.0/CShells.Abstractions.dll")]
    [InlineData("runtimeTargets", "runtimes/linux-x64/lib/net10.0/Npgsql.dll")]
    [InlineData("runtimeTargets", "runtimes/linux-x64/native/libe_sqlite3.so")]
    [InlineData("native", "runtimes/osx-arm64/native/libe_sqlite3.dylib")]
    public void Runtime_assemblies_cannot_hide_inside_an_allowed_package(string kind, string file)
    {
        var assets = RestoredCore();
        var package = assets["targets"]!["net10.0"]!["Microsoft.Extensions.Logging.Abstractions/1.0"]!;
        package[kind] = new JsonObject { [file] = new JsonObject { ["assetType"] = file.Contains("/native/") ? "native" : "runtime" } };
        Assert.Equal([Root + " -> Microsoft.Extensions.Logging.Abstractions -> " + file],
            CoreDependencyGraph.ReadPaths(Project, assets));
    }

    [Fact]
    public void A_private_build_tool_is_excluded_only_while_it_supplies_no_runtime_assets()
    {
        var assets = RestoredCore();
        Assert.Empty(CoreDependencyGraph.ReadPaths(Project, assets));
        assets["targets"]!["net10.0"]!["BuildTool/1.0"]!["runtime"] = new JsonObject { ["tool.dll"] = new JsonObject() };
        Assert.Equal([Root + " -> BuildTool"], CoreDependencyGraph.ReadPaths(Project, assets));
    }

    [Fact]
    public void Removing_one_path_does_not_pay_for_another_or_allow_it_to_return()
    {
        var direct = Root + " -> " + Web;
        var indirect = Root + " -> Helper.Core -> " + Web;
        var other = "Other.Core.csproj [net10.0] -> " + Web;
        Assert.Empty(CoreDependencyGraph.Differences([direct], [direct]));
        Assert.Equal(["New " + other, "New " + indirect, "Stale " + direct],
            CoreDependencyGraph.Differences([direct], [indirect, other]));
        Assert.Equal(["Stale " + direct], CoreDependencyGraph.Differences([direct], []));
        Assert.Equal(["New " + direct], CoreDependencyGraph.Differences([], [direct]));
    }

    [Fact]
    public void Missing_targets_and_disconnected_dependencies_cannot_pass_as_a_clean_installation()
    {
        var assets = RestoredCore();
        var graph = assets["targets"]!["net10.0"]!.AsObject();
        graph["Hidden/1.0"] = new JsonObject { ["type"] = "package" };
        Assert.Throws<InvalidDataException>(() => CoreDependencyGraph.ReadPaths(Project, assets));
        graph.Remove("Hidden/1.0");
        graph.Remove("Microsoft.Extensions.Logging.Abstractions/1.0");
        Assert.Throws<InvalidDataException>(() => CoreDependencyGraph.ReadPaths(Project, assets));
        assets["targets"]!.AsObject().Clear();
        Assert.Throws<InvalidDataException>(() => CoreDependencyGraph.ReadPaths(Project, assets));
    }

    private static JsonObject RestoredCore() => JsonNode.Parse("""
        {
          "project": {
            "restore": {"frameworks": {"net10.0": {"projectReferences": {}}}},
            "frameworks": {
              "net10.0": {
                "frameworkReferences": {"Microsoft.NETCore.App": {}},
                "dependencies": {"BuildTool": {"suppressParent": "All"}, "Microsoft.Extensions.Logging.Abstractions": {}}
              }
            }
          },
          "targets": {
            "net10.0": {
              "BuildTool/1.0": {"type": "package", "build": {"tool.targets": {}}},
              "Microsoft.Extensions.Logging.Abstractions/1.0": {"type": "package"}
            }
          }
        }
        """)!.AsObject();
}
