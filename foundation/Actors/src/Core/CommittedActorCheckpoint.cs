namespace Elsa.Actors.Core;

/// <summary>An actor as its last commit left it.</summary>
public sealed record CommittedActorCheckpoint(string TypeData, string? State, ActorStatus Status, bool Parked);
