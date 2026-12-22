using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelShellStoreConfigurationTests
{
    [Theory]
    [InlineData("SQLite", false)]
    [InlineData("SQLite", true)]
    [InlineData("PostgreSql", false)]
    [InlineData("PostgreSql", true)]
    public void The_historical_upgrade_setting_is_refused_before_registering_the_host(string provider, bool useWebHost)
    {
        var feature = CreateFeature(provider, useWebHost);
        feature.UpgradeActorStoreFormat = true;
        var services = new ServiceCollection();

        var error = Assert.Throws<InvalidOperationException>(() => feature.ConfigureServices(services));

        Assert.Contains(nameof(feature.UpgradeActorStoreFormat), error.Message, StringComparison.Ordinal);
        Assert.Contains("matching historical build", error.Message, StringComparison.Ordinal);
        Assert.Contains("separate empty Actor store", error.Message, StringComparison.Ordinal);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData("SQLite", false, null)]
    [InlineData("SQLite", false, false)]
    [InlineData("SQLite", true, null)]
    [InlineData("SQLite", true, false)]
    [InlineData("PostgreSql", false, null)]
    [InlineData("PostgreSql", false, false)]
    [InlineData("PostgreSql", true, null)]
    [InlineData("PostgreSql", true, false)]
    public void The_current_host_registers_protected_storage_with_the_upgrade_setting_off(
        string provider, bool useWebHost, bool? upgradeSetting)
    {
        var feature = CreateFeature(provider, useWebHost);
        if (upgradeSetting is { } configured)
            feature.UpgradeActorStoreFormat = configured;
        var services = new ServiceCollection();

        feature.ConfigureServices(services);

        var registration = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(KernelShellStorage));
        var storage = Assert.IsAssignableFrom<KernelShellStorage>(registration.ImplementationInstance);
        Assert.True(storage.TakesPreparedStarts);
    }

    private static WorkflowsRuntimeKernelInProcessHostingFeature CreateFeature(string provider, bool useWebHost)
    {
        WorkflowsRuntimeKernelInProcessHostingFeature feature = useWebHost
            ? new WorkflowsRuntimeKernelHostingFeature()
            : new WorkflowsRuntimeKernelInProcessHostingFeature();
        feature.Provider = provider;
        if (provider == "SQLite")
            feature.SqlitePath = Path.Combine(Path.GetTempPath(), $"kernel-store-configuration-{Guid.NewGuid():N}.db");
        return feature;
    }
}
