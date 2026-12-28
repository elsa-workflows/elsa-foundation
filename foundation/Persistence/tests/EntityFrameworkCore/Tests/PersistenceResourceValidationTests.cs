using System.Reflection;
using CShells;
using CShells.Lifecycle;
using Elsa.Persistence.EntityFrameworkCore.ResourceResolution;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Tests;

public sealed class PersistenceResourceValidationTests
{
    private const string Aggregate = "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence";
    private const string Execution = "WorkflowsRuntimeTestScopeEntityFrameworkCorePersistence";

    // Workbench supplies both the feature assembly and the separate schema that owns Workflows.Runtime.
    private static readonly Assembly[] RuntimeAssemblies =
        [typeof(RuntimeArtifactsEntityFrameworkCoreFeature).Assembly, typeof(RuntimeDbContext).Assembly];

    [Fact]
    public void Mixed_shared_context_with_opaque_legacy_configurator_refuses_before_materialization()
    {
        var context = RuntimeContext(new Dictionary<string, string?>
        {
            [$"Elsa:Persistence:Bindings:{Aggregate}"] = "primary"
        }, opaqueExecution: true);
        var root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Elsa:Persistence:Resources:primary:Provider"] = "Sqlite",
            ["Elsa:Persistence:Resources:primary:ConnectionName"] = "Elsa",
            ["ConnectionStrings:Elsa"] = "Data Source=shared.db;Password=connection-canary"
        }).Build();

        var result = EfPersistencePreparation.Prepare(context, root, RuntimeAssemblies);

        Assert.True(result.HasApplicableResource);
        Assert.Contains("resource-ownership-unresolved", result.RefusalCodes);
        Assert.Empty(result.Patch.ConfigurationData);
        Assert.DoesNotContain("connection-canary", System.Text.Json.JsonSerializer.Serialize(result));
    }

    [Fact]
    public void Distinct_runtime_references_are_unverified_offline_but_valid_when_live_values_match()
    {
        var (context, root) = RuntimeAliases();
        var offline = EfPersistencePreparation.Prepare(context, root, RuntimeAssemblies, verifyConnectionValues: false);
        var live = EfPersistencePreparation.Prepare(context, root, RuntimeAssemblies);

        Assert.Empty(offline.RefusalCodes);
        Assert.Contains("target-affinity-unverified", offline.UnresolvedCodes);
        Assert.Equal(4, offline.Patch.ConfigurationData.Count);
        Assert.Equal("SharedA", offline.Patch.ConfigurationData[$"{Aggregate}:ConnectionName"]);
        Assert.Equal("SharedB", offline.Patch.ConfigurationData[$"{Execution}:ConnectionName"]);
        Assert.Empty(live.RefusalCodes);
        Assert.Equal("SharedA", live.Patch.ConfigurationData[$"{Aggregate}:ConnectionName"]);
        Assert.Equal("SharedA", live.Patch.ConfigurationData[$"{Execution}:ConnectionName"]);
        Assert.Equal(4, live.Patch.ConfigurationData.Count);
        Assert.DoesNotContain("target-affinity-unverified", live.UnresolvedCodes);
        Assert.DoesNotContain("Data Source=", System.Text.Json.JsonSerializer.Serialize(live));
    }

    [Theory]
    [InlineData("Data Source=other.db", "resource-context-conflict")]
    [InlineData("", "resource-definition-invalid")]
    public void Live_preparation_rechecks_both_names_on_each_shell_generation(string changedValue, string refusal)
    {
        var (context, root) = RuntimeAliases();
        var first = EfPersistencePreparation.Prepare(context, root, RuntimeAssemblies);
        Assert.Empty(first.RefusalCodes);

        root["ConnectionStrings:SharedB"] = changedValue;
        var next = EfPersistencePreparation.Prepare(context, root, RuntimeAssemblies);

        Assert.Contains(refusal, next.RefusalCodes);
        Assert.Empty(next.Patch.ConfigurationData);
        Assert.Equal("SharedA", first.Patch.ConfigurationData[$"{Execution}:ConnectionName"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Runtime_features_without_the_schema_owner_refuse_before_materialization(bool verifyConnectionValues)
    {
        var (context, root) = RuntimeAliases();
        var result = EfPersistencePreparation.Prepare(context, root,
            [typeof(RuntimeArtifactsEntityFrameworkCoreFeature).Assembly], verifyConnectionValues);

        Assert.Contains("resource-ownership-unresolved", result.RefusalCodes);
        Assert.Empty(result.Patch.ConfigurationData);
    }

    private static (ShellSettingsPreparationContext Context, IConfiguration Root) RuntimeAliases()
    {
        var context = RuntimeContext(new Dictionary<string, string?>
        {
            [$"Elsa:Persistence:Bindings:{Aggregate}"] = "primary",
            [$"Elsa:Persistence:Bindings:{Execution}"] = "alias"
        });
        var root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Elsa:Persistence:Resources:primary:Provider"] = "Sqlite",
            ["Elsa:Persistence:Resources:primary:ConnectionName"] = "SharedA",
            ["Elsa:Persistence:Resources:alias:Provider"] = "Sqlite",
            ["Elsa:Persistence:Resources:alias:ConnectionName"] = "SharedB",
            ["ConnectionStrings:SharedA"] = "Data Source=shared.db",
            ["ConnectionStrings:SharedB"] = "Data Source=shared.db"
        }).Build();
        return (context, root);
    }

    private static ShellSettingsPreparationContext RuntimeContext(
        IReadOnlyDictionary<string, string?> configuration,
        bool opaqueExecution = false) =>
        new(new ShellId("default"), configuration, [Aggregate, Execution], [], [],
            [
                new ShellFeaturePreparationDescriptor(Aggregate, [], typeof(RuntimeArtifactsEntityFrameworkCoreFeature), false),
                new ShellFeaturePreparationDescriptor(Execution, [], typeof(RuntimeWorkflowTestScopeEntityFrameworkCoreFeature), opaqueExecution)
            ],
            [Aggregate, Execution], [], []);
}
