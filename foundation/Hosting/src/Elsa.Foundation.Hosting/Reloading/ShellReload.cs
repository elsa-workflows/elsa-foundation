using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Modularity.Api.Reloading;
using Microsoft.Extensions.Logging;

namespace Elsa.Foundation.Hosting.Reloading;

/// <summary>What the last reload of the host's shells came to.</summary>
internal sealed record LastShellReload(DateTimeOffset At, bool Succeeded);

/// <summary>Builds the active shells of this host again from the settings and packages as they are now, and knows which of them need that.</summary>
internal sealed class ShellReload : IDisposable
{
    private readonly SettingsFiles _files;
    private readonly IRuntimeFeatureCatalog _features;
    private readonly IShellRegistry _registry;
    private readonly TimeProvider _clock;
    private readonly ILogger<ShellReload> _logger;
    private readonly Counter<long> _reloads;
    private readonly ConcurrentDictionary<string, string?> _composing = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConditionalWeakTable<IShell, string> _versions = [];
    private readonly SemaphoreSlim _turn = new(1, 1);

    public ShellReload(SettingsFiles files, IRuntimeFeatureCatalog features, IShellRegistry registry,
        IMeterFactory meters, TimeProvider clock, ILogger<ShellReload> logger)
    {
        (_files, _features, _registry, _clock, _logger) = (files, features, registry, clock, logger);
        var meter = meters.Create("Elsa.Foundation.Hosting");
        _reloads = meter.CreateCounter<long>("elsa.host.shell_reloads", description: "Reloads of this host's shells, by outcome.");
        meter.CreateObservableGauge("elsa.host.settings.pending", () => IsPending() ? 1 : 0,
            description: "1 while the settings files hold something that this host's shells don't use yet.");
    }

    public LastShellReload? Last { get; private set; }

    /// <summary>The version of the settings files that each active shell uses. It is null for a shell that was built while the files changed.</summary>
    public IReadOnlyDictionary<string, string?> VersionsInUse() => _registry.GetActiveShells().ToDictionary(
        shell => shell.Descriptor.Name, shell => _versions.TryGetValue(shell, out var version) ? version : null);

    /// <summary>The active shells that don't use this version.</summary>
    public IReadOnlyList<string> NotUsing(string version) => [.. VersionsInUse().Where(shell => shell.Value != version).Select(shell => shell.Key)];

    /// <summary>Notes what the next generation of a shell is composed from. CShells refuses it when the configuration changes before its features are built.</summary>
    public void Composing(string shell, SettingsOnDisk settings) => _composing[shell] = settings.IsLoaded ? settings.Version : null;

    /// <summary>Notes that the generation that was composed last is starting.</summary>
    public void Starting(IShell shell)
    {
        if (_composing.TryGetValue(shell.Descriptor.Name, out var version) && version is not null)
            _versions.AddOrUpdate(shell, version);
    }

    /// <summary>Reloads all active shells.</summary>
    /// <returns>The number of features that the shells can choose from, and the result of each shell.</returns>
    /// <remarks>No shell was reloaded when it fails with an error that <see cref="SettingsFiles.IsUnreadable"/>.</remarks>
    public Task<(int Features, IReadOnlyList<ReloadResult> Shells)> ReloadAsync(CancellationToken cancellationToken) =>
        ReloadAsync(() => _registry.ReloadActiveWhenSettledAsync(_logger, cancellationToken), cancellationToken);

    /// <summary>Reloads the active shells that don't use the settings in the files.</summary>
    /// <inheritdoc cref="ReloadAsync(CancellationToken)" path="/*[not(self::summary)]"/>
    public Task<(int Features, IReadOnlyList<ReloadResult> Shells)> ReloadOutdatedAsync(CancellationToken cancellationToken) =>
        ReloadAsync(async () =>
        {
            var results = new List<ReloadResult>();
            foreach (var shell in NotUsing(_files.Read().Version))
            {
                try { results.Add(await _registry.ReloadWhenSettledAsync(shell, _logger, cancellationToken)); }
                catch (Exception error) when (error is ShellBlueprintNotFoundException or ShellBlueprintUnavailableException)
                {
                    results.Add(new(shell, null, null, error));
                }
            }
            return results;
        }, cancellationToken);

    public void Dispose() => _turn.Dispose();

    /// <summary>One call at a time.</summary>
    private async Task<(int Features, IReadOnlyList<ReloadResult> Shells)> ReloadAsync(Func<Task<IReadOnlyList<ReloadResult>>> reload, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        var succeeded = false;
        try
        {
            _files.Load();
            var catalog = await _features.RefreshAsync(cancellationToken);
            var results = await reload();
            succeeded = results.All(result => result.Error is null);
            return (catalog.FeatureDescriptors.Count, results);
        }
        finally
        {
            Last = new(_clock.GetUtcNow(), succeeded);
            _reloads.Add(1, new KeyValuePair<string, object?>("outcome", succeeded ? "succeeded" : "failed"));
            _turn.Release();
        }
    }

    private bool IsPending()
    {
        try
        {
            return NotUsing(_files.Read().Version).Count > 0;
        }
        catch (Exception error) when (SettingsFiles.IsUnreadable(error))
        {
            return true;
        }
    }
}
