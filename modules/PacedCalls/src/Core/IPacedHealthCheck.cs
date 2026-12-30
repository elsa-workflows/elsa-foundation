namespace Elsa.PacedCalls.Core;

/// <summary>
/// Implement this on an <see cref="IPacedCallHandler"/> to find out whether a closed endpoint is back without sending it a
/// waiting call. Without it, each test costs a real call, and an endpoint that doesn't recognize repeats can lose that call to
/// <see cref="PacedCallOutcome.Unknown"/>.
/// </summary>
public interface IPacedHealthCheck
{
    /// <summary>
    /// Whether the endpoint can take calls again. Test what a call needs, not only that a server answers. An exception, or no
    /// answer within <see cref="PacedEndpoint.CallTimeout"/>, counts as no.
    /// </summary>
    Task<bool> IsUpAsync(PacedEndpoint endpoint, CancellationToken cancellationToken);
}
