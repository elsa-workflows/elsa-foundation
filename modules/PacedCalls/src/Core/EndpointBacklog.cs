namespace Elsa.PacedCalls.Core;

/// <summary>How an endpoint is doing, over all hosts.</summary>
/// <param name="ClosedAt">Since when the endpoint counts as down.</param>
/// <param name="PausedAt">Since when a person holds its calls.</param>
/// <param name="Waiting">How many calls wait to be sent.</param>
/// <param name="UnderWay">How many calls are under way.</param>
/// <param name="OldestAt">When the oldest of those calls was handed over.</param>
public sealed record EndpointBacklog(string Endpoint, DateTimeOffset? ClosedAt, DateTimeOffset? PausedAt, int Waiting, int UnderWay, DateTimeOffset? OldestAt);
