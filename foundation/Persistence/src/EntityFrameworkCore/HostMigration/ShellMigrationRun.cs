using CShells;
using CShells.Lifecycle;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Persistence.EntityFrameworkCore.HostMigration;

/// <summary>
/// Migrates a shell's stores without starting the shell. CShells builds a shell's services only to activate it, so this asks for an
/// activation, and <see cref="MigrateShellStores"/>, the first initializer to run, migrates and then ends that activation. CShells
/// disposes the shell and never publishes it.
/// </summary>
internal sealed class ShellMigrationRun
{
    private sealed record Request(string Shell, IReadOnlyList<string> Features, ElsaMigrationOutcome Outcome);

    private sealed class ShellMigratedException : Exception;

    // Per call rather than per host, so an activation that anything else asks for is never taken over.
    private readonly AsyncLocal<Request?> _current = new();

    public async Task MigrateAsync(IShellRegistry registry, string shell, ElsaMigrationOutcome outcome, CancellationToken cancellationToken)
    {
        var blueprint = await registry.GetBlueprintAsync(shell, cancellationToken)
            ?? throw new InvalidOperationException($"Shell '{shell}' is not configured any more.");
        var settings = await blueprint.Blueprint.ComposeAsync(cancellationToken);
        _current.Value = new(shell, settings.EnabledFeatures, outcome);
        try
        {
            await registry.ActivateAsync(shell, cancellationToken);
        }
        catch (ShellMigratedException)
        {
            return;
        }
        finally
        {
            _current.Value = null;
        }
        throw new InvalidOperationException($"Shell '{shell}' started instead of being migrated.");
    }

    /// <summary>Migrates the stores of the shell being activated when a migration asked for it, and then ends the activation.</summary>
    public async Task MigrateRequestedAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        if (_current.Value is not { } request)
            return;

        // A shell starts without the features it cannot find and only logs them. Here that would report a complete migration
        // while leaving their tables out.
        var missing = request.Features.Except(services.GetRequiredService<ShellSettings>().EnabledFeatures, StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException(
                $"Shell '{request.Shell}' was not migrated: the app does not contain its feature(s) {string.Join(", ", missing)}.");

        await request.Outcome.MigrateAsync(services.GetServices<IElsaStoreMigration>().Where(store => !store.HostOwned), cancellationToken);
        throw new ShellMigratedException();
    }
}

/// <summary>Runs before every other initializer of a shell, and does nothing unless <see cref="ShellMigrationRun"/> asked for the activation.</summary>
internal sealed class MigrateShellStores(ShellMigrationRun run, IServiceProvider services) : IShellInitializer
{
    internal const int PrepareOrder = int.MinValue;

    public Task InitializeAsync(CancellationToken cancellationToken = default) => run.MigrateRequestedAsync(services, cancellationToken);
}
