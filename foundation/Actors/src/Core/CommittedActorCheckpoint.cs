namespace Elsa.Actors.Core;

/// <summary>The state, status and park flag at the last committed revision of an actor.</summary>
public sealed record CommittedActorCheckpoint(string? State, ActorStatus Status, bool Parked);
