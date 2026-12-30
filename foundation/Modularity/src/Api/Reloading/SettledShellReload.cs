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

    public static async Task<ReloadResult> ReloadWhenSettledAsync(this IShellRegistry registry, string name, ILogger? logger, CancellationToken cancellationToken) =>
        await RetryAsync(registry, await registry.ReloadAsync(name, cancellationToken), logger, cancellationToken);

    /// <summary>
    /// Reloads every active shell. One that fails, or is gone from the configuration, doesn't keep the others from reloading, and
    /// one that reloaded isn't reloaded again for another's retry.
    /// </summary>
    public static async Task<IReadOnlyList<ReloadResult>> ReloadActiveWhenSettledAsync(this IShellRegistry registry, ILogger logger, CancellationToken cancellationToken)
    {
        var results = (await registry.ReloadActiveAsync(null, cancellationToken)).ToArray();
        for (var index = 0; index < results.Length; index++)
        {
            try { results[index] = await RetryAsync(registry, results[index], logger, cancellationToken); }
            catch (Exception error) when (error is ShellBlueprintNotFoundException or ShellBlueprintUnavailableException)
            {
                results[index] = results[index] with { Error = error };
            }
        }
        return results;
    }

    private static async Task<ReloadResult> RetryAsync(IShellRegistry registry, ReloadResult result, ILogger? logger, CancellationToken cancellationToken)
    {
        for (var attempt = 2; attempt <= MaxAttempts && IsConfigurationChangedDuringComposition(result); attempt++)
        {
            logger?.LogInformation("Configuration changed while shell '{ShellName}' was composing; reloading it again (attempt {Attempt} of {MaxAttempts}).", result.Name, attempt, MaxAttempts);
            await Task.Delay(RetryDelay, cancellationToken);
            result = await registry.ReloadAsync(result.Name, cancellationToken);
        }
        return result;
    }

    // CShells exposes no dedicated type for this refusal. Its message is "Configuration changed <phase> shell '<name>'. Retry activation or reload."
    private static bool IsConfigurationChangedDuringComposition(ReloadResult result) =>
        result.Error is InvalidOperationException error
        && error.Message.StartsWith("Configuration changed ", StringComparison.Ordinal)
        && error.Message.EndsWith("Retry activation or reload.", StringComparison.Ordinal);
}
