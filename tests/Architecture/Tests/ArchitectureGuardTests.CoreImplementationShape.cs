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

        var allowedProjects = production.Select(project => project.Name)
            .Where(CoreDependencyGraph.AllowsProject).ToHashSet(StringComparer.Ordinal);
        var violations = projects.SelectMany(project =>
            ForbiddenCoreReferences(Assembly.Load(new AssemblyName(project.Name)), allowedProjects)
                .Select(reference => $"{project.RelativePath} -> {reference}")).ToArray();

        // Remove both compiled references with the remaining HTTP framework dependency.
        string[] known =
        [
            "modules/Http/src/Core/Elsa.Http.Core.csproj -> Microsoft.AspNetCore.Http.Abstractions",
            "modules/Http/src/Core/Elsa.Http.Core.csproj -> Microsoft.AspNetCore.Routing"
        ];
        Assert.Empty(CoreDependencyGraph.Differences(known, violations));
    }

    [Fact]
    public void An_ordinary_default_can_use_an_injected_logger_in_Core()
    {
        var image = FixtureCompiler.Compile("Elsa.Example.Core", """
            using Microsoft.Extensions.Logging;
            internal sealed class OrderCalculator(ILogger<OrderCalculator> logger)
            {
                public bool IsTracing => logger.IsEnabled(LogLevel.Trace);
            }
            """, [typeof(ILogger<>).Assembly]);

        Assert.Empty(ForbiddenCoreReferences(Assembly.Load(image), []));
    }

    [Theory]
    [InlineData(typeof(Microsoft.EntityFrameworkCore.DbContext))]
    [InlineData(typeof(MySqlConnector.MySqlConnection))]
    [InlineData(typeof(Elsa.Workflows.Engine.Persistence.Sqlite.SqliteEngineStoreProvider))]
    [InlineData(typeof(Elsa.Workflows.Engine.Persistence.Server.ServerFoundation))]
    [InlineData(typeof(Microsoft.CodeAnalysis.CSharp.CSharpCompilation))]
    [InlineData(typeof(Microsoft.AspNetCore.Http.HttpContext))]
    public void An_internal_default_cannot_bypass_Core_dependencies_with_a_direct_DLL_reference(Type dependency)
    {
        var image = FixtureCompiler.Compile("Elsa.Example.Core", $$"""
            internal sealed class OrderStore
            {
                internal System.Type Dependency => typeof({{dependency.FullName}});
            }
            """, [dependency.Assembly]);

        Assert.Equal([dependency.Assembly.GetName().Name], ForbiddenCoreReferences(Assembly.Load(image), []));
    }

    [Fact]
    public void A_third_party_provider_is_recognized_by_its_EFCore_assembly_name() =>
        Assert.True(IsForbiddenCoreReference("Example.EFCore.Sqlite", ["Example.EFCore.Sqlite"]));

    [Fact]
    public void A_third_party_DLL_cannot_claim_to_be_a_project_with_a_Core_suffix() =>
        Assert.True(IsForbiddenCoreReference("Example.Scheduler.Core", []));

    private static IEnumerable<string> ForbiddenCoreReferences(Assembly assembly, HashSet<string> allowedProjects) =>
        assembly.GetReferencedAssemblies().Select(reference => reference.Name!)
            .Where(name => IsForbiddenCoreReference(name, allowedProjects));

    private static bool IsForbiddenCoreReference(string name, HashSet<string> allowedProjects) =>
        IsDatabaseProviderPackage(name)
        || PersistenceProviderNeutralityBoundary.IsConcreteProviderProject(name, string.Empty)
        || !(allowedProjects.Contains(name) || CoreDependencyGraph.AllowsPackage(name)
            || File.Exists(Path.Join(RuntimeEnvironment.GetRuntimeDirectory(), name + ".dll")));
}
