using CShells.Lifecycle;
using Elsa.Locking.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Foundation.Hosting.Reloading;

/// <summary>
/// Reloads the shells when the settings files have changed, one host of the cluster at a time. It reads the files itself every
/// few seconds, because a mounted volume often reports no changes.
/// </summary>
internal sealed class ReloadOnSettingsChange(SettingsFiles files, ShellReload reload, IShellRegistry registry, TimeProvider clock,
    ILogger<ReloadOnSettingsChange> logger) : BackgroundService
{
    private const string Setting = "Elsa:Shells:ReloadOnSettingsChange";
    private const string LockName = "elsa:shells:reload-on-settings-change";
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private string? _lastRead;
    private (string? Version, string Error, DateTimeOffset RetryAt)? _failed;

    public static bool IsEnabled(IConfiguration configuration) => bool.TryParse(configuration[Setting], out var enabled) && enabled;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do await CheckAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Looks at the files once, and reloads when they hold something new.</summary>
    internal async Task CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (ReadFiles() is not { } settings) return;
            // Two equal reads in a row: whoever writes the files has finished.
            var settled = settings.Version == _lastRead;
            _lastRead = settings.Version;
            if (!settled || (_failed is { } failed && failed.Version == settings.Version && clock.GetUtcNow() < failed.RetryAt)) return;

            if (IsNeeded(settings)) await ReloadInTurnAsync(cancellationToken);
            _failed = null;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            // Once: a shell that needs a restart, for one, goes on refusing.
            if (_failed?.Version != _lastRead || _failed?.Error != error.Message)
                logger.LogError(error, "Version {Version} of the settings files is not in effect in every shell of this host. It tries again every {RetryDelay}.", _lastRead, RetryDelay);
            _failed = (_lastRead, error.Message, clock.GetUtcNow() + RetryDelay);
        }
    }

    private SettingsOnDisk? ReadFiles()
    {
        try
        {
            return files.Read();
        }
        catch (Exception error) when (SettingsFiles.IsUnreadable(error))
        {
            // Often a file that is being written. The log names it once, and the shells go on with what they have.
            if (_lastRead is not null) logger.LogWarning(error, "The settings files can't be read. This host goes on with the settings it has.");
            _lastRead = null;
            return null;
        }
    }

    /// <summary>Without an active shell the settings still have to be loaded, because the next attempt to start one uses them.</summary>
    private bool IsNeeded(SettingsOnDisk settings) => !settings.IsLoaded || reload.NotUsing(settings.Version).Count > 0;

    private async Task ReloadInTurnAsync(CancellationToken cancellationToken)
    {
        // Any shell that locks across the cluster will do. Without one, this host has only itself to wait for.
        var locks = registry.GetActiveShells().Select(shell => shell.ServiceProvider.GetService<IDistributedLockProvider>()).FirstOrDefault(provider => provider is not null);
        await using var turn = locks is null ? null : await locks.AcquireLockAsync(LockName, Timeout.InfiniteTimeSpan, cancellationToken);
        // Someone else can have reloaded this host while it waited.
        if (!IsNeeded(files.Read())) return;

        var (_, shells) = await reload.ReloadOutdatedAsync(cancellationToken);
        var errors = shells.Select(shell => shell.Error).OfType<Exception>().ToArray();
        if (errors.Length > 0) throw new AggregateException(errors);
        logger.LogInformation("Reloaded {Count} shells with the changed settings files.", shells.Count);
    }
}
