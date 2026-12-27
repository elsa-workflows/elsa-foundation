using Xunit;

namespace Elsa.Workbench.Tests;

public sealed class WorkbenchRuntimeConnectionTests
{
    private const string Artifacts = "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence";
    private const string TestScopes = "WorkflowsRuntimeTestScopeEntityFrameworkCorePersistence";
    private const string Shared = "Data Source=runtime-alias.db";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Runtime_features_share_the_configured_database_when_connection_names_differ(bool legacyTestScope)
    {
        await using var workbench = await WorkbenchProcess.StartAsync(Shell(Shared, legacyTestScope));

        var catalog = await workbench.ReadFeatureCatalogAsync();
        Assert.True(catalog.Single(x => x.Id == Artifacts).Enabled);
        Assert.True(catalog.Single(x => x.Id == TestScopes).Enabled);
        Assert.True(File.Exists(Path.Combine(workbench.ContentRoot, "runtime-alias.db")));
    }

    [Fact]
    public async Task Runtime_features_refuse_different_databases_before_activation()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var workbench = await WorkbenchProcess.StartAsync(Shell("Data Source=other-runtime.db"));
        });

        Assert.Contains("resource-context-conflict", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("other-runtime.db", failure.Message, StringComparison.Ordinal);
    }

    private static WorkbenchShell Shell(string testScopeConnection, bool legacyTestScope = false)
    {
        const string bindings = "CShells:Shells:default:Configuration:Elsa:Persistence:Bindings";
        var settings = new Dictionary<string, string>
        {
            ["Elsa:Persistence:Resources:primary:Provider"] = "Sqlite",
            ["Elsa:Persistence:Resources:primary:ConnectionName"] = "SharedA",
            ["Elsa:Persistence:Resources:alias:Provider"] = "Sqlite",
            ["Elsa:Persistence:Resources:alias:ConnectionName"] = "SharedB",
            ["ConnectionStrings:SharedA"] = Shared,
            ["ConnectionStrings:SharedB"] = testScopeConnection,
            [$"{bindings}:{Artifacts}"] = "primary"
        };
        if (legacyTestScope)
            settings[$"CShells:Shells:default:Features:{TestScopes}:ConnectionName"] = "SharedB";
        else
            settings[$"{bindings}:{TestScopes}"] = "alias";

        return WorkbenchShell.Development with { Settings = settings };
    }
}
