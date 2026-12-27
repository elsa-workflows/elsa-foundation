using Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Contracts;

/// <summary>
/// A committed Actor checkpoint: the user task journal's read of an ordinary Actor, and the inspection read of
/// <see cref="IActorCommittedStateReads"/>.
/// </summary>
public sealed record CommittedActorCheckpoint(string? State, ActorStatus Status, bool Parked);
