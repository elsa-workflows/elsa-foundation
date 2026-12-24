using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Postgres;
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
        Assert.True(Assert.IsType<KernelShellStorage>(registration.ImplementationInstance).IsSelected);
    }

    [Fact]
    public void The_local_worker_refuses_a_registered_custom_provider_before_creating_the_store()
    {
        var services = new ServiceCollection();
        var provider = new CustomEngineStoreProvider("Custom", "unused.db");
        services.AddSingleton<IEngineStoreProvider>(provider);
        var feature = new WorkflowsRuntimeKernelInProcessHostingFeature
        {
            Provider = "custom",
            LocalPickup = new KernelShellStorage.PickupSettings()
        };

        var refused = Assert.Throws<InvalidOperationException>(() => feature.ConfigureServices(services));

        Assert.Contains("Only a built-in engine store can run the local worker", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, provider.Created);
    }

    [Fact]
    public void Without_the_local_worker_a_registered_custom_provider_is_selected_during_post_configuration()
    {
        var services = new ServiceCollection();
        var provider = new CustomEngineStoreProvider("Custom", "unused.db");
        services.AddSingleton<IEngineStoreProvider>(provider);
        var feature = new WorkflowsRuntimeKernelInProcessHostingFeature { Provider = "custom" };

        feature.ConfigureServices(services);
        var registration = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(KernelShellStorage));
        var storage = Assert.IsType<KernelShellStorage>(registration.ImplementationInstance);
        Assert.False(storage.IsSelected);
        Assert.Equal(0, provider.Created);

        feature.PostConfigureServices(services);

        Assert.True(storage.IsSelected);
        Assert.Equal(1, provider.Created);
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

    [Theory]
    [InlineData("SQLite")]
    [InlineData("postgresql")]
    public void A_registered_provider_cannot_take_a_built_in_name(string name)
    {
        var services = new ServiceCollection();
        var feature = CreateFeature("SQLite", useWebHost: false);
        feature.ConfigureServices(services);
        services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider(name, "unused.db"));

        Assert.Contains("is built in", Assert.Throws<InvalidOperationException>(() => feature.PostConfigureServices(services)).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("custom")]
    [InlineData("SQLite")]
    public void A_provider_that_is_not_registered_as_an_instance_is_refused(string selected)
    {
        var services = new ServiceCollection();
        var feature = CreateFeature(selected, useWebHost: false);
        feature.ConfigureServices(services);
        services.AddSingleton<IEngineStoreProvider>(_ => new CustomEngineStoreProvider("Custom", "unused.db"));

        Assert.Contains("as an instance", Assert.Throws<InvalidOperationException>(() => feature.PostConfigureServices(services)).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_registered_store_for_several_hosts_gets_what_a_built_in_one_gets(bool useWebHost)
    {
        var builtIn = Compose(new PostgresEngineStoreProvider(null, (_, _) => Task.CompletedTask), custom: false);
        var registered = Compose(new PostgresEngineStoreProvider(null, (_, _) => Task.CompletedTask), custom: true);

        Assert.Equal(builtIn.Order(StringComparer.Ordinal), registered.Order(StringComparer.Ordinal));
        Assert.Contains(typeof(KernelPeerRouteGuard).FullName, registered);

        string[] Compose(IEngineStoreProvider store, bool custom)
        {
            var services = new ServiceCollection();
            var feature = CreateFeature(custom ? "custom" : "PostgreSQL", useWebHost);
            feature.AtomicAdmission = true;
            feature.ConfigureServices(services);
            var provider = new CustomEngineStoreProvider("Custom", store);
            services.AddSingleton<IEngineStoreProvider>(provider);
            feature.PostConfigureServices(services);
            Assert.Equal(custom ? 1 : 0, provider.Created);
            return [.. services.Where(descriptor => !descriptor.IsKeyedService)
                .Select(descriptor => descriptor.ImplementationType?.FullName ?? descriptor.ServiceType.FullName!)];
        }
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
