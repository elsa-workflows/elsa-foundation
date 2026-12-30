using CShells.Lifecycle;
using Microsoft.Extensions.Logging;

namespace Elsa.Modularity.Api.Reloading;

/// <summary>Reloads shells while the file watcher may still report the configuration change that asked for it.</summary>
/// <remarks>
/// The watcher's debounced event can land after the configuration was read again. When it lands while CShells composes the
/// new generation, CShells refuses that generation as composed from changing configuration and asks for a retry. Only that
/// refusal is retried, at most three attempts in all, each after a pause longer than the file provider's default reload
/// delay (250 ms) so a later watcher event can land first; every other failure is returned from its first attempt.
/// </remarks>
internal static class SettledShellReload
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(300);

    public static Task<ReloadResult> ReloadWhenSettledAsync(this IShellRegistry registry, string name, ILogger? logger, CancellationToken cancellationToken) =>
        RetryAsync(() => registry.ReloadAsync(name, cancellationToken), IsConfigurationChangedDuringComposition, logger, cancellationToken);

    /// <summary>Reloads every active shell. One that fails, or is gone from the configuration, doesn't keep the others from reloading.</summary>
    public static Task<IReadOnlyList<ReloadResult>> ReloadActiveWhenSettledAsync(this IShellRegistry registry, ILogger logger, CancellationToken cancellationToken) =>
        RetryAsync(() => registry.ReloadActiveAsync(null, cancellationToken), results => results.Any(IsConfigurationChangedDuringComposition), logger, cancellationToken);

    private static async Task<T> RetryAsync<T>(Func<Task<T>> reload, Func<T, bool> isUnsettled, ILogger? logger, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var result = await reload();
            if (attempt == MaxAttempts || !isUnsettled(result)) return result;
            logger?.LogInformation("Configuration changed while a shell was composing; reloading again (attempt {Attempt} of {MaxAttempts}).", attempt + 1, MaxAttempts);
            await Task.Delay(RetryDelay, cancellationToken);
        }
    }

    // CShells exposes no dedicated type for this refusal. Its message is "Configuration changed <phase> shell '<name>'. Retry activation or reload."
    private static bool IsConfigurationChangedDuringComposition(ReloadResult result) =>
        result.Error is InvalidOperationException error
        && error.Message.StartsWith("Configuration changed ", StringComparison.Ordinal)
        && error.Message.EndsWith("Retry activation or reload.", StringComparison.Ordinal);
}
