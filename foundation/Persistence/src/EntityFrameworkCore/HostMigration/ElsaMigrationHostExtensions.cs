using CShells.Lifecycle;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.HostMigration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// The namespace of AddElsa, so that an app needs one using for both.
namespace Elsa.Hosting;

/// <summary>Lets an app apply Elsa's migrations through its own executable, before it runs.</summary>
public static class ElsaMigrationHostExtensions
{
    /// <summary>Registers what <see cref="MigrateElsaAsync"/> needs on the host container. It changes nothing about a normal start.</summary>
    public static IServiceCollection AddElsaMigrations(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ShellMigrationRun)))
            return services;

        // An instance, so that every shell container CShells copies it into shares the host's.
        services.AddSingleton(new ShellMigrationRun());
        return services.AddShellInitializer<MigrateShellStores>(LifecyclePhase.Prepare, MigrateShellStores.PrepareOrder);
    }

    /// <summary>
    /// Applies the pending migrations of every Elsa store this app uses, the workflow engine's included, whatever migrate policy the
    /// app starts under. Call it after building the host and instead of running it: it starts no web server, hosted service or shell.
    /// </summary>
    /// <remarks>
    /// Stores are migrated one by one, not in one transaction. After a failure, calling it again continues with what is
    /// left. Hosts that call it together wait for each other (<see cref="EfMigrationLock"/>).
    /// </remarks>
    /// <exception cref="InvalidOperationException">Elsa is not enabled, a feature is missing, or the app is already running.</exception>
    /// <exception cref="EfPostMigrationRequiredException">Everything was migrated, and a module needs a data step that never runs by itself.</exception>
    public static async Task MigrateElsaAsync(this IHost host, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        var services = host.Services;
        var run = services.GetService<ShellMigrationRun>() ?? throw new InvalidOperationException(
            $"Elsa is not enabled with these settings, so there is nothing to migrate. An app that enables it registers {nameof(AddElsaMigrations)} on its services.");
        var registry = services.GetService<IShellRegistry>();
        // A shell can be active before the host has started, and a started host need not have one.
        var started = services.GetService<IHostApplicationLifetime>()?.ApplicationStarted.IsCancellationRequested ?? false;
        if (started || registry?.GetActiveShells().Count > 0)
            throw new InvalidOperationException($"Call {nameof(MigrateElsaAsync)} before the app runs: it has started already.");
        var shells = registry is null ? [] : await ReadShellNamesAsync(registry, cancellationToken);
        if (registry is not null && shells.Count == 0)
            throw new InvalidOperationException("Elsa is not enabled with these settings: no shell is configured, so there is nothing to migrate.");

        var outcome = new ElsaMigrationOutcome();
        // Without shells the app composed Elsa on its own container, so its stores are all here.
        await outcome.MigrateAsync(services.GetServices<IElsaStoreMigration>(), cancellationToken);
        foreach (var name in shells)
            await run.MigrateAsync(registry!, name, outcome, cancellationToken);
        outcome.EnsureComplete();
    }

    private static async Task<IReadOnlyList<string>> ReadShellNamesAsync(IShellRegistry registry, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        string? cursor = null;
        do
        {
            var page = await registry.ListAsync(new ShellListQuery(cursor), cancellationToken);
            names.AddRange(page.Items.Select(shell => shell.Name));
            cursor = page.NextCursor;
        } while (cursor is not null);
        return names;
    }
}
