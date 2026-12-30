namespace Elsa.PacedCalls.Core;

/// <summary>
/// Decides when a failed call is tried again. A store asks this while it holds the endpoint's lock, so an implementation
/// only calculates: no I/O, no clock.
/// </summary>
public interface IRetryRule
{
    /// <summary>The wait before the next attempt, or <c>null</c> to give up.</summary>
    TimeSpan? DelayAfter(PacedCall failed, PacedEndpoint endpoint);
}
