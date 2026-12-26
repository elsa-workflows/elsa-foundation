using System.Text.Json;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// The Elsa 3.6.3 workflow options (#6068): each converts, or is reported. The incident strategy's mapping has its own
/// tests (<see cref="Elsa3IncidentStrategyTests"/>); here it appears for reusable workflows and the import plan.
/// </summary>
public sealed class Elsa3WorkflowOptionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Elsa.Workflows.ActivationValidators.AllowAlwaysStrategy, Elsa.Workflows.Core")]
    [InlineData("Elsa.Workflows.ActivationValidators.AllowAlwaysStrategy")]
    [InlineData("Elsa.Workflows.Activation.Strategies.AllowAlwaysStrategy, Elsa.Workflows.Core")]
    public async Task An_activation_strategy_that_allows_every_start_converts(string? source)
    {
        var result = await ConvertAsync(options => options.ActivationStrategyType = source);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Path == "$.options.activationStrategyType");
        Assert.Null(result.Value!.State.StrategyOptions?.ActivationStrategyType);
    }

    [Theory]
    [InlineData("Elsa.Workflows.Runtime.ActivationValidators.SingletonStrategy, Elsa.Workflows.Runtime", "Singleton", "another workflow dispatches")]
    [InlineData("Elsa.Workflows.Runtime.ActivationValidators.SingletonStrategy", "Singleton", "another workflow dispatches")]
    [InlineData("Elsa.Workflows.Runtime.ActivationValidators.CorrelatedSingletonStrategy, Elsa.Workflows.Runtime", "CorrelatedSingleton", "refuses a start without a correlation id")]
    [InlineData("Elsa.Workflows.Runtime.ActivationValidators.CorrelationStrategy, Elsa.Workflows.Runtime", "Correlation", "only a run of a workflow that also uses Correlation")]
    public async Task A_built_in_activation_strategy_keeps_its_name(string source, string alias, string warning)
    {
        var result = await ConvertAsync(options => options.ActivationStrategyType = source);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(alias, result.Value!.State.StrategyOptions?.ActivationStrategyType);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Path == "$.options.activationStrategyType");
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.ActivationStrategyLimitsDiffer, diagnostic.Code);
        Assert.Contains(warning, diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Acme.Workflows.SingletonStrategy, Acme")]
    [InlineData("Elsa.Workflows.Runtime.ActivationValidators.SingletonStrategy, Acme")]
    [InlineData("Acme.Workflows.OnlyOnWeekdays, Acme")]
    [InlineData("Elsa.Workflows.ActivationValidators.AllowAlwaysStrategy, Acme")]
    public async Task A_custom_activation_strategy_is_refused_with_guidance(string source)
    {
        var result = await ConvertAsync(options => options.ActivationStrategyType = source);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Path == "$.options.activationStrategyType");
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.WorkflowOptionUnsupported, diagnostic.Code);
        Assert.Contains("write it as an Elsa 4 activation strategy", diagnostic.Guidance);
        Assert.DoesNotContain(source, diagnostic.Message + diagnostic.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ActivityExecuted")]
    [InlineData("Every 10 seconds")]
    public async Task A_commit_strategy_converts_with_a_behaviour_warning(string name)
    {
        var result = await ConvertAsync(options => options.CommitStrategyName = name);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Path == "$.options.commitStrategyName");
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.CommitStrategyNotCarried, diagnostic.Code);
        Assert.Contains("set the converted workflow's persistence mode to Durable", diagnostic.Guidance);
        Assert.Null(result.Value!.State.StrategyOptions?.PersistenceMode);
    }

    /// <summary>Elsa 3 let a single activity name a commit strategy too (#6690).</summary>
    [Theory]
    [InlineData("Elsa.WriteLine")]
    [InlineData("Elsa.Correlate")]
    public async Task An_activitys_commit_strategy_converts_with_a_behaviour_warning(string type)
    {
        var step = Activity("step", type, (type == "Elsa.WriteLine" ? "text" : "correlationId", Literal("acme")));
        step.CustomProperties = JsonSerializer.Deserialize<Elsa3ActivityCustomProperties>("""{"commitStrategyName":"Executed"}""", new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", step)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.CommitStrategyNotCarried);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.EndsWith("['customProperties.commitStrategyName']", diagnostic.Path, StringComparison.Ordinal);
        Assert.Contains("persistence mode to Durable", diagnostic.Guidance);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task No_commit_strategy_means_no_warning(string? name)
    {
        var result = await ConvertAsync(options => options.CommitStrategyName = name);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.CommitStrategyNotCarried);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, null, false)]
    [InlineData(false, true, false)]
    [InlineData(null, true, false)]
    public async Task Consuming_workflows_that_Elsa3_updated_on_publish_are_reported(bool? reusable, bool? autoUpdate, bool reported)
    {
        var result = await ConvertAsync(options =>
        {
            options.UsableAsActivity = reusable;
            options.AutoUpdateConsumingWorkflows = autoUpdate;
        }, isReusable: reusable == true);

        var warnings = result.Diagnostics.Where(d => d.Code == Elsa3ActivityDiagnosticCodes.ConsumersPinned).ToArray();
        if (!reported)
        {
            Assert.Empty(warnings);
            return;
        }

        var diagnostic = Assert.Single(warnings);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal("$.options.autoUpdateConsumingWorkflows", diagnostic.Path);
        Assert.Contains("publish it again", diagnostic.Guidance);
    }

    /// <summary>
    /// A reusable workflow converts to an activity, where the calling workflow's strategies apply, as they did in Elsa 3:
    /// its own incident, activation and commit strategies are not read, so none refuses or warns.
    /// </summary>
    [Fact]
    public async Task A_reusable_workflow_does_not_read_its_run_strategies()
    {
        var result = await ConvertAsync(options =>
        {
            options.UsableAsActivity = true;
            options.IncidentStrategyType = "Acme.Incidents.NotifyOperationsStrategy, Acme.Incidents";
            options.ActivationStrategyType = "Elsa.Workflows.Runtime.ActivationValidators.SingletonStrategy, Elsa.Workflows.Runtime";
            options.CommitStrategyName = "ActivityExecuted";
        }, isReusable: true);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Path?.StartsWith("$.options.", StringComparison.Ordinal) == true);
        Assert.Null(result.Value!.State.StrategyOptions?.IncidentStrategy);
        Assert.Null(result.Value.State.StrategyOptions?.ActivationStrategyType);
    }

    /// <summary>Each option is part of the import plan's identity, so changing one in Elsa 3 asks for a new review.</summary>
    [Theory]
    [InlineData("incident")]
    [InlineData("activation")]
    [InlineData("category")]
    [InlineData("commit")]
    public async Task Each_option_is_part_of_the_import_plan(string option)
    {
        var before = ReusableActivityImportFixtures.Workflow("acme.lookup", "lookup-v1", 1, true, Elsa3FlowchartDiagnosticsTests.Write("looked-up"));
        var after = ReusableActivityImportFixtures.Workflow("acme.lookup", "lookup-v1", 1, true, Elsa3FlowchartDiagnosticsTests.Write("looked-up"));
        switch (option)
        {
            case "incident": after.Options.IncidentStrategyType = "Elsa.Workflows.IncidentStrategies.FaultStrategy, Elsa.Workflows.Core"; break;
            case "activation": after.Options.ActivationStrategyType = "Elsa.Workflows.ActivationValidators.AllowAlwaysStrategy, Elsa.Workflows.Core"; break;
            case "category": after.Options.ActivityCategory = "Acme orders"; break;
            case "commit": after.Options.CommitStrategyName = "ActivityExecuted"; break;
        }
        var analyzer = new ReusableActivityCollectionAnalyzer();

        var first = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection([before]));
        var second = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection([after]));

        Assert.NotEqual(first.PlanId, second.PlanId);
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(Action<Elsa3WorkflowOptions> configure, bool isReusable = false)
    {
        var definition = ConversionServices.Definition(Sequence("root"));
        configure(definition.Options);
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition, isReusable: isReusable,
            feature: new Elsa3MappingFeature { ApplyElsa3NullPolicies = false });
    }
}
