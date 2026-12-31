using Elsa.Workflows.Engine.Serving;
using CShells.DependencyInjection;
using CShells.Lifecycle;
using Elsa.Modularity.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core.WorkloadClasses;
using Elsa.Workflows.Engine.Hosting.WorkloadClasses;
using Elsa.Workflows.Engine.Persistence.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class EngineShellStoreConfigurationTests
{
    [Theory]
    [InlineData("SQLite", false)]
    [InlineData("SQLite", true)]
    [InlineData("PostgreSql", false)]
    [InlineData("PostgreSql", true)]
    [InlineData("SqlServer", false)]
    [InlineData("MySql", false)]
    public void The_host_registers_protected_storage(string provider, bool useWebHost)
    {
        var feature = CreateFeature(provider, useWebHost);
        var services = new ServiceCollection();

        feature.ConfigureServices(services);

        var registration = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(EngineShellStorage));
        Assert.True(Assert.IsType<EngineShellStorage>(registration.ImplementationInstance).IsSelected);
        // A reload runs two engines for a while, and a SQLite file has one owner.
        Assert.Equal(provider == "SQLite", services.Any(descriptor => descriptor.ServiceType == typeof(ShellRestartRequirement)));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(32, 0)]
    public void A_host_that_could_never_run_a_job_is_refused(int perHost, int perWorkflow)
    {
        var feature = CreateFeature("SQLite", useWebHost: false);
        (feature.JobsPerHost, feature.JobsPerWorkflow) = (perHost, perWorkflow);

        Assert.Contains("JobsPerHost and JobsPerWorkflow", Assert.Throws<InvalidOperationException>(() =>
            feature.ConfigureServices(new ServiceCollection())).Message, StringComparison.Ordinal);
    }

    /// <summary>The refusals also show that a shell's configuration reaches these settings.</summary>
    [Theory]
    [InlineData("JobAttempts", "0", "Set JobAttempts, and MaxAttempts under Jobs")]
    [InlineData("LostJobAttempts", "0", "Set LostJobAttempts to 1 or more")]
    [InlineData("Jobs:Acme.SendInvoice:MaxAttempts", "0", "Set JobAttempts, and MaxAttempts under Jobs")]
    [InlineData("Jobs:Acme.SendInvoice:FirstDelay", "-00:00:01", "Set JobAttempts, and MaxAttempts under Jobs")]
    [InlineData("Jobs:Acme.SendInvoice:Pool", "e mail", "Name at least one pool in JobPools")]
    [InlineData("JobPools:0", "", "Name at least one pool in JobPools")]
    [InlineData("TenantRequestsPerSecond", "0", "Set TenantRequestsPerSecond to 1 or more")]
    [InlineData("WorkloadClasses:batch:Workers", "1", "The engine store SQLite has no workload classes")]
    [InlineData("WorkloadClasses:batch:Workers", "5", "0 to 4 Workers")]
    [InlineData("WorkloadClasses:batch:Number", "5", "its own Number from 1 to 4")]
    [InlineData("WorkloadClasses:a batch:Workers", "1", "The name of a workload class")]
    public async Task A_setting_that_makes_no_sense_is_refused(string setting, string value, string expected)
    {
        const string feature = $"CShells:Shells:{InProcessShellHost.ShellName}:Features:{WorkflowsEngineHostingFeature.FeatureName}";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{feature}:SqlitePath"] = "unused.db",
            [$"{feature}:{setting}"] = value
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration);
        services.AddCShells(shells => shells
            .WithAssemblies(InProcessShellHost.Assemblies)
            .WithConfigurationProvider(configuration));
        await using var host = services.BuildServiceProvider();

        var refused = await Record.ExceptionAsync(() => host.GetRequiredService<IShellRegistry>().GetOrActivateAsync(InProcessShellHost.ShellName));

        Assert.Contains(expected, refused?.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "report", "its own Number")]
    [InlineData(2, "nightly", "'nightly' is in the Workflows of the workload classes 'batch' and 'reports'")]
    public void Two_workload_classes_that_claim_the_same_are_refused(int number, string workflow, string expected)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => ComposeWithClasses(new()
        {
            ["batch"] = new() { Number = 1, Workflows = ["nightly"] },
            ["reports"] = new() { Number = number, Workflows = [workflow] }
        }));

        Assert.Contains(expected, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_job_pool_of_a_workload_class_with_a_wrong_name_is_refused()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => ComposeWithClasses(new() { ["batch"] = new() { JobPool = "e mail" } }));

        Assert.Contains("JobPool under WorkloadClasses", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_second_workload_classifier_is_refused()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => ComposeWithClasses(new() { ["batch"] = new() },
            services => services.AddSingleton<IWorkloadClassifier, NoClasses>().AddSingleton<IWorkloadClassifier, NoClasses>()));

        Assert.Contains("one workload classifier", refused.Message, StringComparison.Ordinal);
    }

    private static void ComposeWithClasses(Dictionary<string, WorkloadClassSettings> classes, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        var feature = CreateFeature("PostgreSql", useWebHost: false);
        feature.WorkloadClasses = classes;
        feature.ConfigureServices(services);
        configure?.Invoke(services);
        feature.PostConfigureServices(services);
    }

    private sealed class NoClasses : IWorkloadClassifier
    {
        public string? Classify(WorkloadStart start) => null;
    }

    [Fact]
    public void An_unknown_provider_is_refused_with_the_names_that_can_be_used()
    {
        var services = new ServiceCollection();
        var feature = new WorkflowsEngineHostingFeature { Provider = "MongoDb" };
        feature.ConfigureServices(services);
        services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider("Custom", "unused.db"));

        var refused = Assert.Throws<InvalidOperationException>(() => feature.PostConfigureServices(services));

        Assert.Contains("'MongoDb'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("SQLite, PostgreSQL, SqlServer, MySQL, Custom", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("custom")]
    [InlineData("SQLite")]
    public void Two_providers_with_one_name_are_refused(string selected)
    {
        var services = new ServiceCollection();
        var feature = CreateFeature(selected, useWebHost: false);
        feature.ConfigureServices(services);
        services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider("Custom", "first.db"));
        services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider("CUSTOM ", "second.db"));

        Assert.Contains("More than one", Assert.Throws<InvalidOperationException>(() => feature.PostConfigureServices(services)).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SQLite")]
    [InlineData("postgresql")]
    [InlineData("SqlServer")]
    [InlineData("MySQL")]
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
        var builtIn = Compose(new ServerEngineStoreProvider("PostgreSQL", (_, _) => Task.CompletedTask), custom: false);
        var registered = Compose(new ServerEngineStoreProvider("PostgreSQL", (_, _) => Task.CompletedTask), custom: true);

        Assert.Equal(builtIn.Order(StringComparer.Ordinal), registered.Order(StringComparer.Ordinal));
        Assert.Contains(typeof(EnginePeerRouteGuard).FullName, registered);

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
        var feature = new WorkflowsEngineHostingFeature { Provider = "custom", AtomicAdmission = true };
        feature.ConfigureServices(services);
        services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider("Custom", "unused.db"));

        Assert.Contains("Atomic admission requires an engine store that supports it",
            Assert.Throws<InvalidOperationException>(() => feature.PostConfigureServices(services)).Message, StringComparison.Ordinal);
    }

    private static WorkflowsEngineHostingFeature CreateFeature(string provider, bool useWebHost)
    {
        WorkflowsEngineHostingFeature feature = useWebHost
            ? new WorkflowsRuntimeHostingFeature()
            : new WorkflowsEngineHostingFeature();
        feature.Provider = provider;
        if (provider == "SQLite")
            feature.SqlitePath = Path.Combine(Path.GetTempPath(), $"engine-store-configuration-{Guid.NewGuid():N}.db");
        return feature;
    }
}
