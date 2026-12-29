using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.Scheduling.Activities;

/// <summary>
/// Derives the stimulus identity of a <see cref="Cron"/> start trigger: the opaque
/// <c>(StimulusType, StimulusHash)</c> pair by which the engine finds the workflows that an expression starts.
/// </summary>
internal static class CronStimulus
{
    /// <summary>The stimulus type shared by every cron trigger.</summary>
    public const string StimulusType = "Cron";

    /// <summary>
    /// Normalizes an authored cron literal to its canonical hash input: trimmed, with internal whitespace runs
    /// collapsed to a single space, so <c>"0 * * * *"</c> and <c>"0   *  * * *"</c> resolve to the same routing
    /// key. The field values themselves are preserved verbatim.
    /// </summary>
    public static string Normalize(string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        return string.Join(' ', expression.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Computes the deterministic stimulus hash for a cron literal — a SHA-256 digest with the engine's
    /// <c>sha256:</c> prefix — stable across processes and machines.
    /// </summary>
    public static string Hash(string expression)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(expression)));
        return $"sha256:{Convert.ToHexString(digest).ToLowerInvariant()}";
    }

    /// <summary>Builds the trigger stimulus descriptor for a cron literal.</summary>
    public static TriggerStimulusDescriptor DescribeTrigger(string expression) =>
        new(StimulusType, Hash(expression), correlationScope: null);
}
