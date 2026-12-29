using System.Reflection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Architecture.Tests;

public sealed partial class ArchitectureGuardTests
{
    // Project and package checks cannot see a provider DLL referenced directly by a Core assembly.
    [Fact]
    public void Core_projects_do_not_compile_against_persistence_providers()
    {
        var projects = ProjectFiles()
            .Where(project => ModuleRoots.IsProductionPath(project.RelativePath)
                && project.Name.EndsWith(".Core", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(projects);

        var violations = projects.SelectMany(project =>
            ProviderReferences(Assembly.Load(new AssemblyName(project.Name)))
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

        Assert.Empty(ProviderReferences(Assembly.Load(image)));
    }

    [Theory]
    [InlineData(typeof(Microsoft.EntityFrameworkCore.DbContext))]
    [InlineData(typeof(MySqlConnector.MySqlConnection))]
    public void A_provider_reference_in_an_internal_default_is_still_a_Core_dependency(Type dependency)
    {
        var image = FixtureCompiler.Compile("Elsa.Example.Core", $$"""
            internal sealed class OrderStore({{dependency.FullName}} provider)
            {
                internal void Close() => provider.Dispose();
            }
            """, [dependency.Assembly]);

        Assert.Equal([dependency.Assembly.GetName().Name], ProviderReferences(Assembly.Load(image)));
    }

    private static IEnumerable<string> ProviderReferences(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => IsDatabaseProviderPackage(name)
                || PersistenceProviderNeutralityBoundary.IsConcreteProviderProject(name, string.Empty));
}
