using System.Reflection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Architecture.Tests;

public sealed partial class ArchitectureGuardTests
{
    // A direct DLL reference can bypass both ProjectReference and PackageReference checks.
    [Fact]
    public void Core_projects_do_not_compile_against_implementation_or_provider_assemblies()
    {
        var projects = ProjectFiles()
            .Where(project => ModuleRoots.IsProductionPath(project.RelativePath)
                && project.Name.EndsWith(".Core", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(projects);

        var violations = projects.SelectMany(project =>
            ForbiddenCoreReferences(Assembly.Load(new AssemblyName(project.Name)))
                .Select(reference => $"{project.RelativePath} -> {reference}"));
        Assert.Empty(violations);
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

        Assert.Empty(ForbiddenCoreReferences(Assembly.Load(image)));
    }

    [Theory]
    [InlineData(typeof(Microsoft.EntityFrameworkCore.DbContext))]
    [InlineData(typeof(MySqlConnector.MySqlConnection))]
    [InlineData(typeof(Elsa.Workflows.Engine.Persistence.Sqlite.SqliteEngineStoreProvider))]
    [InlineData(typeof(Elsa.Workflows.Engine.Persistence.Server.ServerFoundation))]
    public void A_provider_reference_in_an_internal_default_is_still_a_Core_dependency(Type dependency)
    {
        var image = FixtureCompiler.Compile("Elsa.Example.Core", $$"""
            internal sealed class OrderStore
            {
                internal System.Type Provider => typeof({{dependency.FullName}});
            }
            """, [dependency.Assembly]);

        Assert.Equal([dependency.Assembly.GetName().Name], ForbiddenCoreReferences(Assembly.Load(image)));
    }

    [Fact]
    public void A_third_party_provider_is_recognized_by_its_EFCore_assembly_name() =>
        Assert.True(IsForbiddenCoreReference("Example.EFCore.Sqlite"));

    private static IEnumerable<string> ForbiddenCoreReferences(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(reference => reference.Name!).Where(IsForbiddenCoreReference);

    private static bool IsForbiddenCoreReference(string name) =>
        IsDatabaseProviderPackage(name)
        || PersistenceProviderNeutralityBoundary.IsConcreteProviderProject(name, string.Empty)
        || ProjectGraph.IsElsa(name) && !CoreDependencyGraph.AllowsProject(name);
}
