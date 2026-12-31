using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.Scheduling.Activities;

/// <summary>
/// Derives the stimulus identity of a <see cref="Timer"/> start trigger: the opaque
/// <c>(StimulusType, StimulusHash)</c> pair by which the engine finds the workflows that an interval starts.
/// </summary>
internal static class TimerStimulus
{
    /// <summary>The stimulus type shared by every interval timer trigger.</summary>
    public const string StimulusType = "Timer";

    /// <summary>
    /// Normalizes an authored interval literal to its canonical hash input. Only surrounding whitespace is
    /// trimmed; the literal is otherwise preserved verbatim, so two authors who wrote the same interval get the
    /// same routing key.
    /// </summary>
    public static string Normalize(string interval)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interval);
        return interval.Trim();
    }

    /// <summary>
    /// Computes the deterministic stimulus hash for an interval literal — a SHA-256 digest with the engine's
    /// <c>sha256:</c> prefix — stable across processes and machines.
    /// </summary>
    public static string Hash(string interval)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(interval)));
        return $"sha256:{Convert.ToHexString(digest).ToLowerInvariant()}";
    }

    /// <summary>Builds the trigger stimulus descriptor for an interval literal.</summary>
    public static TriggerStimulusDescriptor DescribeTrigger(string interval) =>
        new(StimulusType, Hash(interval), correlationScope: null);
}
