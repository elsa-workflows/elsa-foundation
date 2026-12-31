namespace Elsa.PacedCalls.Core;

/// <summary>What all hosts together know about one endpoint. A store changes it under a lock, so the hosts never let too many calls through.</summary>
public sealed record EndpointGate
{
    public required string Endpoint { get; init; }

    /// <summary>How many calls may be under way now. Below the endpoint's own limit while it recovers.</summary>
    public required int ParallelCalls { get; init; }

    /// <summary>The earliest moment for the next call, or while the gate is closed for the next test call or health check.</summary>
    public required DateTimeOffset NextStartAt { get; init; }

    public int FailuresInARow { get; init; }

    /// <summary>Since when the endpoint counts as down.</summary>
    public DateTimeOffset? ClosedAt { get; init; }

    /// <summary>How many tests of the closed gate failed since a call was last answered. A good health check counts too until then.</summary>
    public int FailedTests { get; init; }

    /// <summary>Since when a person holds the calls. A store then asks <see cref="IPacingRule"/> for no call and no health check.</summary>
    public DateTimeOffset? PausedAt { get; init; }

    public bool IsClosed => ClosedAt is not null;

    public static EndpointGate Open(PacedEndpoint endpoint, DateTimeOffset now) =>
        new() { Endpoint = endpoint.Name, ParallelCalls = endpoint.MaxParallelCalls, NextStartAt = now };
}
