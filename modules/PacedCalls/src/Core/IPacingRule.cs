namespace Elsa.PacedCalls.Core;

/// <summary>
/// Decides when the next call to an endpoint may start, and what a result means for the ones after it. A store asks this
/// while it holds the endpoint's lock, so an implementation only calculates: no I/O, no clock.
/// </summary>
public interface IPacingRule
{
    /// <summary>
    /// The gate after one more call started, or <c>null</c> when none may start now. A closed gate lets one test call through at
    /// a time, or none when the endpoint <see cref="PacedEndpoint.HasHealthCheck"/>.
    /// </summary>
    /// <param name="callsUnderWay">How many calls to the endpoint are under way on all hosts.</param>
    EndpointGate? TryStart(EndpointGate gate, int callsUnderWay, PacedEndpoint endpoint, DateTimeOffset now);

    /// <summary>The gate after a call brought back a result.</summary>
    /// <param name="isTest">Whether the call was sent to a closed gate, to find out if the endpoint is back.</param>
    EndpointGate Settle(EndpointGate gate, CallResult result, bool isTest, PacedEndpoint endpoint, DateTimeOffset now);

    /// <summary>
    /// The gate after a health check started, or <c>null</c> when none may start now. Only asked for a closed gate whose
    /// <see cref="EndpointGate.NextStartAt"/> has passed. The new <see cref="EndpointGate.NextStartAt"/> is the end of this check's
    /// turn: until then no other check starts, and a result counts.
    /// </summary>
    EndpointGate? TryStartHealthCheck(EndpointGate gate, int callsUnderWay, PacedEndpoint endpoint, DateTimeOffset now);

    /// <summary>The gate after a health check, in its own turn, found the endpoint up or down.</summary>
    EndpointGate SettleHealthCheck(EndpointGate gate, bool isUp, PacedEndpoint endpoint, DateTimeOffset now);
}
