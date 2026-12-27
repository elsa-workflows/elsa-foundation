# Actor extension points

The public contracts live in `Elsa.Actors.Core`. See [ADR 0105](../../../../docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md)
for the deployment boundary and [the foundation contract](../../../../docs/architecture/foundation-contract.md)
for delivery and recovery guarantees.

## Overridable contracts

This package registers no default services. The host supplies the turn and job context for each invocation.

## Implementable contributor interfaces

There is no fan-in handler. The host selects a single actor type by key. In the composed engine,
[the host](../../../../engine/src/Hosting/EngineShellRuntime.cs) passes the primary actor in
`EngineOwnerSettings.Actor` and an optional schedule actor in `EngineOwnerSettings.Schedule` to the
experimental [`IEngineStore.CreateOwner(EngineOwnerSettings)`](../../../../engine/src/Elsa.Workflows.Engine/Actors/IEngineStore.cs).
Both SQLite and server providers use this entry point.

### Actor types and capabilities

- [`IActorType`](Turns.cs) handles messages in `TurnAsync(IActorTurn, CancellationToken)`, runs background
  attempts in `ExecuteJobAsync(IJob, CancellationToken)` and reconstructs waits in `RestoreWaits(ActorHeader, string)`.
- [`IActorTerminalDeletionGuard`](ActorTerminalDeletionGuard.cs) adds an external check before retirement.
  Set `HasExternalDeletionGuard` when `ProtectsTerminalDeletionAsync` must check outstanding obligations.
- [`IActorContributions`](Turns.cs) declares the data types in `ContributionTypes` that an actor needs to stage.
  Obtain `IActorContributionSink` from the supplied turn and call `Add<T>` only during that invocation.
  Ordinary actors only use `IActorTurn`.

**Known implementations** (cross-domain, `Elsa.Workflows.Engine.Model`)

- [`WorkflowActor`](../../../../engine/src/Model/WorkflowActors/WorkflowActor.cs) implements all three interfaces.
  The [workflow adapter](../../../../engine/src/Serving/EXTENSION_POINTS.md#recorded-values) documents the current bindings.
- [`ScheduleActor`](../../../../engine/src/Model/WorkflowActors/ScheduleActor.cs) implements `IActorType` alone.

### Provider mappings

- [`IActorContributionMapper<T>`](Contributions.cs) maps one declared value using the provider's tenant, reference,
  revision, fenced time and per-type ordinal. A provider registers one mapper per actor key and contribution type.
- [`IActorRowStager`](Contributions.cs) accepts the registered row type only during that call. The provider owns the
  transaction and saves the staged rows with the actor. The [EF provider](../../../../engine/src/Persistence/EntityFrameworkCore/EfStore.RecordedValues.cs)
  maps recorded values for both first turns and continuations.

## Events

This package publishes no framework events. The host delivers inbox messages to the selected actor.
