using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

public sealed class Elsa3IncidentStrategyTests
{
    [Theory]
    [InlineData("Elsa.Workflows.IncidentStrategies.FaultStrategy, Elsa.Workflows.Core", "Fault")]
    [InlineData("Elsa.Workflows.IncidentStrategies.ContinueWithIncidentsStrategy, Elsa.Workflows.Core, Version=3.6.3.0", "ContinueWithIncidents")]
    [InlineData("Elsa.Workflows.IncidentStrategies.ContinueWithIncidentsStrategy", "ContinueWithIncidents")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    public async Task Built_ins_are_pinned_and_an_omitted_strategy_inherits_the_host(string? source, string? alias)
    {
        var result = await ConvertAsync(source);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var strategy = result.Value!.State.StrategyOptions?.IncidentStrategy;
        Assert.Equal(alias, strategy?.Alias);
        Assert.Equal(alias is null ? null : "1", strategy?.Version);
    }

    [Theory]
    [InlineData("Custom.FaultStrategy, Custom")]
    [InlineData("Elsa.Workflows.IncidentStrategies.FaultStrategy, Custom")]
    [InlineData("elsa.workflows.incidentstrategies.faultstrategy, Elsa.Workflows.Core")]
    public async Task A_custom_strategy_is_refused_with_guidance(string source)
    {
        var result = await ConvertAsync(source);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Path == "$.options.incidentStrategyType");
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.WorkflowOptionUnsupported, diagnostic.Code);
        Assert.Contains("FaultStrategy becomes Fault and ContinueWithIncidentsStrategy becomes ContinueWithIncidents", diagnostic.Guidance);
        Assert.Contains("write it as an Elsa 4 incident strategy", diagnostic.Guidance);
        Assert.DoesNotContain(source, diagnostic.Message + diagnostic.Guidance, StringComparison.Ordinal);
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(string? source)
    {
        var definition = ConversionServices.Definition(Sequence("root"));
        definition.Options.IncidentStrategyType = source;
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition,
            feature: new Elsa3MappingFeature { ApplyElsa3NullPolicies = false });
    }
}
