using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Architecture.Tests;

public sealed partial class ArchitectureGuardTests
{
    // A direct DLL reference can bypass both ProjectReference and PackageReference checks.
    [Fact]
    public void Core_projects_do_not_compile_against_implementation_or_provider_assemblies()
    {
        var production = ProjectFiles().Where(project => ModuleRoots.IsProductionPath(project.RelativePath)).ToArray();
        var projects = production.Where(project => project.Name.EndsWith(".Core", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(projects);

        var references = production.Select(project => project.Name).Where(CoreDependencyGraph.AllowsProject)
            .Union(projects.Select(project => project.Name))
            .ToDictionary(name => name, name => References(Assembly.Load(new AssemblyName(name))));
        var violations = projects.SelectMany(project =>
            ForbiddenCoreReferences(references[project.Name], references)
                .Select(reference => $"{project.RelativePath} -> {reference}")).ToArray();

        // Remove both compiled references with the remaining HTTP framework dependency.
        string[] known =
        [
            "modules/Http/src/Core/Elsa.Http.Core.csproj -> Microsoft.AspNetCore.Http.Abstractions",
            "modules/Http/src/Core/Elsa.Http.Core.csproj -> Microsoft.AspNetCore.Routing"
        ];
        Assert.Empty(CoreDependencyGraph.Differences(known, violations));
    }

    [Theory]
    [InlineData("Example.Http.Core", "Microsoft.AspNetCore.Http.Abstractions")]
    [InlineData("Example.Primitives", "MySqlConnector")]
    public void Core_projects_cannot_hide_a_DLL_dependency_behind_a_helper(string helper, string dependency)
    {
        Assert.Equal([helper], ForbiddenCoreReferences([helper], []));
        var paths = ForbiddenCoreReferences([helper], new() { [helper] = [dependency] });
        Assert.Equal([$"{helper} -> {dependency}"], paths);
    }

    [Fact]
    public void Core_projects_can_use_an_ordinary_default_with_an_injected_logger()
    {
        var image = FixtureCompiler.Compile("Elsa.Example.Core", """
            using Microsoft.Extensions.Logging;
            internal sealed class OrderCalculator(ILogger<OrderCalculator> logger)
            {
                public bool IsTracing => logger.IsEnabled(LogLevel.Trace);
            }
            """, [typeof(ILogger<>).Assembly]);

        Assert.Empty(ForbiddenCoreReferences(References(Assembly.Load(image)), []));
    }

    [Theory]
    [InlineData(typeof(Microsoft.EntityFrameworkCore.DbContext))]
    [InlineData(typeof(MySqlConnector.MySqlConnection))]
    [InlineData(typeof(Elsa.Workflows.Engine.Persistence.Sqlite.SqliteEngineStoreProvider))]
    [InlineData(typeof(Elsa.Workflows.Engine.Persistence.Server.ServerFoundation))]
    [InlineData(typeof(Microsoft.CodeAnalysis.CSharp.CSharpCompilation))]
    [InlineData(typeof(Microsoft.AspNetCore.Http.HttpContext))]
    public void Core_projects_cannot_bypass_dependency_rules_with_a_direct_DLL_reference(Type dependency)
    {
        var image = FixtureCompiler.Compile("Elsa.Example.Core", $$"""
            internal sealed class OrderStore
            {
                internal System.Type Dependency => typeof({{dependency.FullName}});
            }
            """, [dependency.Assembly]);

        Assert.Equal([dependency.Assembly.GetName().Name], ForbiddenCoreReferences(References(Assembly.Load(image)), []));
    }

    private static string[] References(Assembly assembly) =>
        [.. assembly.GetReferencedAssemblies().Select(reference => reference.Name!)];

    private static string[] ForbiddenCoreReferences(string[] references, Dictionary<string, string[]> projects)
    {
        var findings = new List<string>();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        Visit(references, string.Empty);
        return [.. findings];

        void Visit(string[] current, string prefix)
        {
            foreach (var name in current)
            {
                if (CoreDependencyGraph.AllowsProject(name) && projects.TryGetValue(name, out var helper))
                {
                    if (!visiting.Add(name))
                        throw new InvalidDataException($"Cyclic compiled reference to {prefix}{name}.");

                    Visit(helper, $"{prefix}{name} -> ");
                    visiting.Remove(name);
                }
                else if (!CoreDependencyGraph.AllowsPackage(name)
                         && !File.Exists(Path.Join(RuntimeEnvironment.GetRuntimeDirectory(), name + ".dll")))
                    findings.Add(prefix + name);
            }
        }
    }
}
