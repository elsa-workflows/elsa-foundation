# Actor extension points

The public contracts live in `Elsa.Actors.Core`. See [ADR 0105](../../../../docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md)
for the deployment boundary and [the foundation contract](../../../../docs/architecture/foundation-contract.md)
for delivery and recovery guarantees.

## Actor types

Implement `IActorType` for each actor type key. The host calls `TurnAsync` with an `IActorTurn` for one
invocation, calls `ExecuteJobAsync` with an `IJob` for a background attempt and uses `RestoreWaits` to
rebuild waits from committed state. Implement `IActorTerminalDeletionGuard` when retiring a checkpoint
requires checking external obligations.

## Optional contributions

An actor type that stages extra data implements `IActorContributions` and lists the required types in
`ContributionTypes`. Obtain `IActorContributionSink` from the supplied turn and call `Add<T>` only during
that invocation. The host supplies the capability for declaring actors. Ordinary actors only use
`IActorTurn`. The [workflow adapter](../../../../engine/src/Serving/EXTENSION_POINTS.md#recorded-values)
documents its current bindings.
