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
    public void The_host_registers_protected_storage(string provider, bool useWebHost)
    {
        var feature = CreateFeature(provider, useWebHost);
        var services = new ServiceCollection();

        feature.ConfigureServices(services);

        var registration = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(KernelShellStorage));
        Assert.IsAssignableFrom<KernelShellStorage>(registration.ImplementationInstance);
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
