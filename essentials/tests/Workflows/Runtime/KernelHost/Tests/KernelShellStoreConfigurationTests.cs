using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Foundation.Hosting;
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

    [Fact]
    public void An_unknown_provider_is_refused_with_the_names_that_can_be_used()
    {
        var services = new ServiceCollection();
        var feature = new WorkflowsRuntimeKernelInProcessHostingFeature { Provider = "MongoDb" };
        feature.ConfigureServices(services);
        services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider("Custom", "unused.db"));

        var refused = Assert.Throws<InvalidOperationException>(() => feature.PostConfigureServices(services));

        Assert.Contains("'MongoDb'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("SQLite, PostgreSQL, Custom", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_providers_with_the_selected_name_are_refused()
    {
        var services = new ServiceCollection();
        var feature = new WorkflowsRuntimeKernelInProcessHostingFeature { Provider = "custom" };
        feature.ConfigureServices(services);
        services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider("Custom", "first.db"));
        services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider("CUSTOM", "second.db"));

        Assert.Contains("More than one", Assert.Throws<InvalidOperationException>(() => feature.PostConfigureServices(services)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Atomic_admission_is_refused_for_a_registered_store_that_cannot_share_a_transaction()
    {
        var services = new ServiceCollection();
        var feature = new WorkflowsRuntimeKernelInProcessHostingFeature { Provider = "custom", AtomicAdmission = true };
        feature.ConfigureServices(services);
        services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider("Custom", "unused.db"));

        Assert.Contains("Atomic admission requires a kernel store that supports it",
            Assert.Throws<InvalidOperationException>(() => feature.PostConfigureServices(services)).Message, StringComparison.Ordinal);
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
