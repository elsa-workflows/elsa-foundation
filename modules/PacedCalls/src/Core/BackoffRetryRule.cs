namespace Elsa.PacedCalls.Core;

/// <summary>Waits longer after each failed attempt, and gives up after <see cref="PacedEndpoint.MaxAttempts"/>.</summary>
internal sealed class BackoffRetryRule : IRetryRule
{
    // A call that has only been a test call so far has no failed attempts of its own, and waits as after its first one.
    public TimeSpan? DelayAfter(PacedCall failed, PacedEndpoint endpoint) => failed.FailedAttempts >= endpoint.MaxAttempts
        ? null
        : endpoint.RetryDelay.Delay(Math.Max(0, failed.FailedAttempts - 1));
}
