using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Hosting;
using Elsa.Persistence.EntityFrameworkCore.HostMigration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Tests;

/// <summary>What an app's own migration step (#2570) migrates, what it leaves alone and what it refuses.</summary>
public sealed class MigrateElsaTests
{
    private const string ShellName = "app";

    [Fact]
    public async Task Migrates_the_hosts_stores_and_then_every_shells_without_starting_anything()
    {
        var log = new List<string>();
        using var host = BuildHost(log, shells => AddAppShell(shells).AddShell("second", shell => shell.WithFeature(OrdersFeature.Name)),
            services => services.AddSingleton<IElsaStoreMigration>(new Store(log, "host", hostOwned: true)));

        await host.MigrateElsaAsync();

        // The shells hold a copy of the host's registration and leave it alone.
        Assert.Equal("host", log[0]);
        Assert.Equal(["orders", "orders"], log.Skip(1));
        Assert.Empty(host.Services.GetRequiredService<IShellRegistry>().GetActiveShells());
    }

    [Fact]
    public async Task Leaves_a_normal_start_unchanged_even_after_a_migration()
    {
        var log = new List<string>();
        using var host = BuildHost(log, AddAppShell);
        await host.MigrateElsaAsync();
        log.Clear();

        var registry = host.Services.GetRequiredService<IShellRegistry>();
        var shell = await registry.ActivateAsync(ShellName);

        Assert.Equal(["shell started"], log);
        await registry.DrainAsync(shell);
    }

    [Fact]
    public async Task Migrates_the_stores_of_an_app_without_shells()
    {
        var log = new List<string>();
        using var host = BuildHost(log, shells: null, services => services
            .AddSingleton<IElsaStoreMigration>(new Store(log, "host", hostOwned: true))
            .AddSingleton<IElsaStoreMigration>(new Store(log, "module")));

        await host.MigrateElsaAsync();

        Assert.Equal(["host", "module"], log);
    }

    [Fact]
    public async Task Refuses_a_shell_whose_feature_the_app_does_not_contain()
    {
        var log = new List<string>();
        using var host = BuildHost(log, shells => shells.AddShell(ShellName, shell => shell.WithFeature(OrdersFeature.Name).WithFeature("NotShipped")));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => host.MigrateElsaAsync());

        Assert.Contains("NotShipped", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(log);
    }

    [Fact]
    public async Task Refuses_an_app_with_an_active_shell()
    {
        var log = new List<string>();
        using var host = BuildHost(log, AddAppShell);
        var registry = host.Services.GetRequiredService<IShellRegistry>();
        var shell = await registry.ActivateAsync(ShellName);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.MigrateElsaAsync());

        Assert.DoesNotContain("orders", log);
        await registry.DrainAsync(shell);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refuses_an_app_that_has_started_without_an_active_shell(bool withShells)
    {
        var log = new List<string>();
        using var lifetime = new StartedLifetime();
        using var host = BuildHost(log, withShells ? AddAppShell : null, services => services
            .AddSingleton<IHostApplicationLifetime>(lifetime)
            .AddSingleton<IElsaStoreMigration>(new Store(log, "host", hostOwned: true)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.MigrateElsaAsync());

        Assert.Empty(log);
    }

    [Fact]
    public async Task Refuses_an_app_that_does_not_enable_Elsa()
    {
        using var unregistered = new BuiltHost(new ServiceCollection().BuildServiceProvider());
        using var withoutShells = BuildHost([], shells => shells);
        using var withoutStores = BuildHost([], shells: null);

        foreach (var host in new[] { unregistered, withoutShells, withoutStores })
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => host.MigrateElsaAsync());
            Assert.StartsWith("Elsa is not enabled", refusal.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Stops_at_a_store_that_fails()
    {
        var log = new List<string>();
        var failure = new TimeoutException();
        using var host = BuildHost(log, AddAppShell, services => services.AddSingleton<IElsaStoreMigration>(new Store(log, "host", hostOwned: true, failure)));

        Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() => host.MigrateElsaAsync()));

        Assert.Equal(["host"], log);
    }

    [Fact]
    public async Task Reports_a_required_data_step_only_after_migrating_the_rest()
    {
        var log = new List<string>();
        var required = new EfPostMigrationRequiredException("Host", [], "Host needs a data step.");
        using var host = BuildHost(log, AddAppShell, services => services.AddSingleton<IElsaStoreMigration>(new Store(log, "host", hostOwned: true, required)));

        Assert.Same(required, await Assert.ThrowsAsync<EfPostMigrationRequiredException>(() => host.MigrateElsaAsync()));

        Assert.Equal(["host", "orders"], log);
    }

    private static CShellsBuilder AddAppShell(CShellsBuilder shells) => shells.AddShell(ShellName, shell => shell.WithFeature(OrdersFeature.Name));

    private static IHost BuildHost(List<string> log, Func<CShellsBuilder, CShellsBuilder>? shells, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton(log).AddElsaMigrations();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        configure?.Invoke(services);
        if (shells is not null)
            services.AddCShells(builder => shells(builder.WithAssemblies(typeof(OrdersFeature).Assembly)));
        return new BuiltHost(services.BuildServiceProvider());
    }

    /// <summary>A host that was built and is never started, which the migration has to be content with.</summary>
    private sealed class BuiltHost(ServiceProvider services) : IHost
    {
        public IServiceProvider Services => services;
        public Task StartAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("The migration started the host.");
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() => services.Dispose();
    }

    private sealed class StartedLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted { get; } = new(canceled: true);
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => _stopping.Token;
        public void StopApplication() => _stopping.Cancel();
        public void Dispose() => _stopping.Dispose();
    }

    private sealed class Store(List<string> log, string name, bool hostOwned = false, Exception? failure = null) : IElsaStoreMigration
    {
        public bool HostOwned => hostOwned;

        public Task MigrateAsync(CancellationToken cancellationToken)
        {
            log.Add(name);
            return failure is null ? Task.CompletedTask : Task.FromException(failure);
        }
    }

    [ShellFeature(Name)]
    public sealed class OrdersFeature : IShellFeature
    {
        public const string Name = "MigrateElsaOrders";

        public void ConfigureServices(IServiceCollection services) => services
            .AddSingleton<IElsaStoreMigration>(provider => new Store(provider.GetRequiredService<List<string>>(), "orders"))
            .AddShellInitializer<ShellStarted>(LifecyclePhase.Prepare, order: -1000);
    }

    private sealed class ShellStarted(List<string> log) : IShellInitializer
    {
        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            log.Add("shell started");
            return Task.CompletedTask;
        }
    }
}
