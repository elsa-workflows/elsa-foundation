using System.Reflection;
using CShells;
using CShells.Lifecycle;
using Elsa.Persistence.EntityFrameworkCore.ResourceResolution;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Tests;

/// <summary>
/// Which features of a shell take the host's provider: those that would otherwise use SQLite because neither their own
/// settings, a persistence resource nor their configuring code names a provider.
/// </summary>
public sealed class EfHostProviderTests
{
    private const string Module = "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence";
    private const string Sibling = "WorkflowsRuntimeTestScopeEntityFrameworkCorePersistence";

    private static readonly Assembly[] HostAssemblies =
    [
        typeof(EfHostProviderTests).Assembly,
        typeof(RuntimeArtifactsEntityFrameworkCoreFeature).Assembly,
        typeof(RuntimeDbContext).Assembly
    ];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void A_module_that_names_no_provider_uses_the_hosts(string? own)
    {
        var patch = Prepare(Host("PostgreSql"), new() { [$"{Module}:Provider"] = own }, Feature<RuntimeArtifactsEntityFrameworkCoreFeature>(Module));

        Assert.Equal(KeyValuePair.Create<string, string?>($"{Module}:Provider", "PostgreSql"), Assert.Single(patch));
    }

    [Fact]
    public void A_modules_own_provider_wins()
    {
        var patch = Prepare(Host("PostgreSql"), new() { [$"{Module.ToLowerInvariant()}:provider"] = "Sqlite" },
            Feature<RuntimeArtifactsEntityFrameworkCoreFeature>(Module));

        Assert.Empty(patch);
    }

    [Fact]
    public void The_shells_configuration_wins_over_the_hosts()
    {
        var patch = Prepare(Host("PostgreSql"), Host("SqlServer"), Feature<RuntimeArtifactsEntityFrameworkCoreFeature>(Module));

        Assert.Equal("SqlServer", patch[$"{Module}:Provider"]);
    }

    [Fact]
    public void Without_a_host_provider_nothing_changes()
    {
        Assert.Empty(Prepare([], [], Feature<RuntimeArtifactsEntityFrameworkCoreFeature>(Module)));
    }

    [Fact]
    public void A_feature_configured_in_code_is_left_alone()
    {
        Assert.Empty(Prepare(Host("PostgreSql"), [], new ShellFeaturePreparationDescriptor(Module, [], typeof(RuntimeArtifactsEntityFrameworkCoreFeature), true)));
    }

    /// <summary>The workflow engine's feature is one: it names a provider, and finds its database by settings of its own.</summary>
    [Fact]
    public void A_feature_that_takes_no_connection_by_name_is_left_alone()
    {
        Assert.Empty(Prepare(Host("PostgreSql"), [], Feature<SelfConnectingFeature>("SelfConnecting")));
    }

    [Fact]
    public void A_feature_that_stores_nothing_through_a_module_is_left_alone()
    {
        Assert.Empty(Prepare(Host("PostgreSql"), [], Feature<ModulelessFeature>("Moduleless")));
    }

    [Fact]
    public void A_persistence_resource_wins_and_the_other_features_still_follow_the_host()
    {
        var host = Host("PostgreSql");
        host["Elsa:Persistence:Resources:primary:Provider"] = "Sqlite";
        host["Elsa:Persistence:Resources:primary:ConnectionName"] = "Elsa";
        host["ConnectionStrings:Elsa"] = "Data Source=shared.db";

        var patch = Prepare(host, new() { [$"Elsa:Persistence:Bindings:{Module}"] = "primary" },
            Feature<RuntimeArtifactsEntityFrameworkCoreFeature>(Module), Feature<FollowingFeature>("Following"));

        Assert.Equal("Sqlite", patch[$"{Module}:Provider"]);
        Assert.Equal("PostgreSql", patch["Following:Provider"]);
    }

    /// <summary>Two features of one database context must agree, and the one that follows the host is compared with what it follows.</summary>
    [Fact]
    public void A_feature_that_follows_the_host_is_compared_by_the_hosts_provider()
    {
        var host = Host("PostgreSql");
        host["Elsa:Persistence:Resources:primary:Provider"] = "Sqlite";
        host["Elsa:Persistence:Resources:primary:ConnectionName"] = "Elsa";
        host["ConnectionStrings:Elsa"] = "Data Source=shared.db";

        var result = EfPersistencePreparation.Prepare(
            Context(new() { [$"Elsa:Persistence:Bindings:{Module}"] = "primary" },
                Feature<RuntimeArtifactsEntityFrameworkCoreFeature>(Module), Feature<RuntimeWorkflowTestScopeEntityFrameworkCoreFeature>(Sibling)),
            Configuration(host), HostAssemblies);

        Assert.Contains("resource-context-conflict", result.RefusalCodes);
        Assert.Empty(result.Patch.ConfigurationData);
    }

    private static IReadOnlyDictionary<string, string?> Prepare(
        Dictionary<string, string?> host, Dictionary<string, string?> shell, params ShellFeaturePreparationDescriptor[] features)
    {
        var result = EfPersistencePreparation.Prepare(Context(shell, features), Configuration(host), HostAssemblies);

        Assert.Empty(result.RefusalCodes);
        return result.Patch.ConfigurationData;
    }

    private static Dictionary<string, string?> Host(string provider) => new() { [EfHostProvider.ConfigurationKey] = provider };

    private static IConfiguration Configuration(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static ShellFeaturePreparationDescriptor Feature<T>(string id) => new(id, [], typeof(T), false);

    private static ShellSettingsPreparationContext Context(Dictionary<string, string?> shell, params ShellFeaturePreparationDescriptor[] features)
    {
        var ids = features.Select(feature => feature.Id).ToArray();
        return new(new ShellId("default"), shell, ids, [], [], features, ids, [], []);
    }

    [UsesEfModule("Tests.Following")]
    private sealed class FollowingFeature
    {
        public string Provider { get; set; } = "Sqlite";
        public string? ConnectionName { get; set; }
    }

    [UsesEfModule("Tests.SelfConnecting")]
    private sealed class SelfConnectingFeature
    {
        public string Provider { get; set; } = "Sqlite";
    }

    private sealed class ModulelessFeature
    {
        public string Provider { get; set; } = "Sqlite";
        public string? ConnectionName { get; set; }
    }
}
