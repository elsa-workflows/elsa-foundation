namespace Elsa.PacedCalls.Core;

/// <summary>A wait that starts at <paramref name="Initial"/> and grows by <paramref name="Factor"/> up to <paramref name="Maximum"/>.</summary>
public sealed record Backoff(TimeSpan Initial, double Factor, TimeSpan Maximum)
{
    /// <summary>The wait after <paramref name="step"/> earlier waits; the first one is step 0.</summary>
    public TimeSpan Delay(int step) =>
        TimeSpan.FromMilliseconds(Math.Min(Maximum.TotalMilliseconds, Initial.TotalMilliseconds * Math.Pow(Factor, step)));
}
