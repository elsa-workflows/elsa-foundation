namespace Elsa.PacedCalls.Core;

/// <summary>What all hosts together know about one endpoint. A store changes it under a lock, so the hosts never let too many calls through.</summary>
public sealed record EndpointGate
{
    public required string Endpoint { get; init; }

    /// <summary>How many calls may be under way now. Below the endpoint's own limit while it recovers.</summary>
    public required int ParallelCalls { get; init; }

    /// <summary>The earliest moment for the next call, or for the next test call while the gate is closed.</summary>
    public required DateTimeOffset NextStartAt { get; init; }

    public int FailuresInARow { get; init; }

    /// <summary>Since when the endpoint counts as down.</summary>
    public DateTimeOffset? ClosedAt { get; init; }

    /// <summary>How many test calls failed since the gate closed.</summary>
    public int FailedTests { get; init; }

    public bool IsClosed => ClosedAt is not null;

    public static EndpointGate Open(PacedEndpoint endpoint, DateTimeOffset now) =>
        new() { Endpoint = endpoint.Name, ParallelCalls = endpoint.MaxParallelCalls, NextStartAt = now };
}
