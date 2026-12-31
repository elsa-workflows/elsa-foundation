# Actor extension points

The public contracts live in `Elsa.Actors.Core`. See [ADR 0105](../../../../docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md)
for the deployment boundary and [the foundation contract](../../../../docs/architecture/foundation-contract.md)
for delivery and recovery guarantees.

## Overridable contracts

This package registers no default services. The host supplies the turn and job context for each invocation.

### Actor ingress

[`IIngress`](Ingress.cs) is a host-supplied delivery contract *(Core — Elsa.Actors.Core)*.
A host selects one store and opens its ingress. There is no default registration. Implement it when
providing a store that accepts messages. Callers use `SendAsync` for admission and `RequestAsync`
for a reply. Both take the host's `BoundScope`, target, id, kind, payload, options and cancellation
token. See the [delivery rules](../../../../docs/architecture/foundation-contract.md#ingress-iingress).

**Known implementations** (cross-domain, workflow engine)

- [`SqliteEmbeddedHosting.Ingress`](../../../../engine/src/Persistence/Sqlite/SqliteEmbeddedIngress.cs)
  serves the embedded SQLite host.
- [`ServerFoundation`](../../../../engine/src/Persistence/Server/ServerFoundation.cs) exposes server ingress.
  [`ServerRootIngress`](../../../../engine/src/Persistence/EntityFrameworkCore/ServerRootIngress.cs)
  implements the underlying relational operations.

### Actor reads and retention

Implement these contracts when supplying a store. The host opens the selected store's reads and
supplies the `BoundScope`. The package registers no default reader or retention service. Each read
must use one committed snapshot and respect scope isolation. See the [read guarantees](../../../../docs/architecture/foundation-contract.md#read-models-iactorreads).

[`IActorReads`](Reads.cs) *(Core — Elsa.Actors.Core)*. Use for point reads, actor lists, journal tails and inbox pages.

```csharp
ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default);
ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null,
    CancellationToken cancellationToken = default);
ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
    CancellationToken cancellationToken = default);
ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
    CancellationToken cancellationToken = default);
```

[`IActorParkInboxReads`](Reads.cs) *(Core — Elsa.Actors.Core)*. Support operators inspecting a park.
The recovery check says which modes an operator can use. The inbox read returns null if the selection changed.

```csharp
ValueTask<bool> CanRecoverAsync(BoundScope scope, ActorRef actor, string selection, RecoverMode mode,
    CancellationToken cancellationToken = default);
ValueTask<Page<ParkInboxEntry>?> ReadParkInboxAsync(BoundScope scope, ActorRef actor, string selection,
    PageToken? from = null, CancellationToken cancellationToken = default);
```

[`IActorCommittedStateReads`](Reads.cs) *(Core — Elsa.Actors.Core)*. Let an actor type project its
[last committed state](CommittedActorCheckpoint.cs) for inspection.

```csharp
ValueTask<CommittedActorCheckpoint?> ReadCommittedStateAsync(BoundScope scope, ActorRef actor,
    CancellationToken cancellationToken = default);
```

[`IActorCommittedRetirementReads`](Reads.cs) *(Core — Elsa.Actors.Core)*. Let callers confirm deletion
of an actor known to have existed.

```csharp
ValueTask<bool> HasCommittedRetirementAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default);
```

[`IActorLabelCounts`](Reads.cs) *(Core — Elsa.Actors.Core)*. Count a tenant's actors by the value of a label
without reading each actor. Actors without the label are returned.

```csharp
ValueTask<ActorLabelCounts> CountByLabelAsync(BoundScope scope, string type, string label, CancellationToken cancellationToken = default);
```

[`IActorSequencedJournalReads`](Reads.cs) *(Core — Elsa.Actors.Core)*. Supply sequence bounds and
retained journal entries together for readers that need a stable snapshot.

```csharp
ValueTask<ActorSequencedJournalPage?> ReadSequencedJournalAsync(BoundScope scope, ActorRef actor, long afterSequence,
    long? upperSequence, int limit, CancellationToken cancellationToken = default);
```

[`IActorRetentionPolicies`](RetentionPolicies.cs) *(Core — Elsa.Actors.Core)*. Expose to trusted hosts that
change retention windows or sweep expired actors. Check the policy revision on changes and the
actor's deletion guard on sweeps.

```csharp
ValueTask<ActorRetentionPolicy> ReadRetentionPolicyAsync(BoundScope scope, CancellationToken cancellationToken = default);
ValueTask<ActorRetentionPolicyChange> TryApplyRetentionPolicyAsync(BoundScope scope, long expectedRevision,
    ActorRetentionWindows proposed, long automaticNewlyEligibleLimit, string? confirmation = null, CancellationToken cancellationToken = default);
ValueTask<ActorRetentionPage> DeleteExpiredAsync(BoundScope scope, IActorType actor, int limit, ActorRetentionCursor? from = null,
    CancellationToken cancellationToken = default);
```

**Known implementations**

- [`ActorReads`](../Actors/Admissions/ActorReads.cs) in `Elsa.Actors` implements the five shared read interfaces.
  [`RootReads`](../../../../engine/src/Elsa.Workflows.Engine/Actors/RootReads.cs) in `Elsa.Workflows.Engine`
  delegates those reads to it for both providers.
- [`RootRetention`](../../../../engine/src/Elsa.Workflows.Engine/Actors/RootRetention.cs) in `Elsa.Workflows.Engine`
  implements the retention operations for both providers.
- [SQLite reads](../../../../engine/src/Persistence/Sqlite/SqliteEmbeddedReads.cs) supply the read interfaces.
  [`SqliteEmbeddedFoundation`](../../../../engine/src/Persistence/Sqlite/SqliteEmbeddedFoundation.cs)
  binds the retention operations to its file.
- [`ServerFoundation`](../../../../engine/src/Persistence/Server/ServerFoundation.cs) supplies the reads
  of server stores and binds the retention operations to them.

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

### Retained first response

[`IRetainedRootResponseTurn`](RetainedRootResponse.cs) is a separate capability of the supplied turn.
A qualified, persisted root calls `void RetainFirstResponse(string key, string? payload)` to stage the
first response under a host-owned key. A null payload records completion without a response.

**Known implementation** (built-in actor runtime)

- [`ActorAdapter.ActorTurn`](../Actors/Durable/ActorTurn.cs)
  stages the response in the turn commit. The engine's [`WorkflowActor`](../../../../engine/src/Model/WorkflowActors/WorkflowActor.cs)
  requests this capability when the host supplies a retained response key.

### Provider mappings

These are synchronous provider extensions *(Core — Elsa.Actors.Core)*. There is no fan-in event.
The provider selects exactly one mapper by actor key and contribution type. The composed store also projects its journal.

- [`IActorContributionMapper<T>`](Contributions.cs) maps one contribution through
  `void Map(T data, ActorContributionContext context, IActorRowStager rows)`. The provider supplies the tenant,
  exact reference, revision, store time and one-based ordinal for that contribution type.
  [`ActorOwners`](../Persistence/EntityFrameworkCore/Commits/ActorOwners.cs) selects a mapping for each declared type
  through [`ContributionMapping.Bind`](../Persistence/EntityFrameworkCore/ContributionMapping.cs).
  `ContributionBindings.Stage` dispatches the call.
- [`IActorJournalProjector`](Contributions.cs) receives one `ActorJournalRow` at a time in append order through
  `void Project(ActorJournalRow journal, IActorRowStager rows)`. The entry count includes gaps.
  The provider binds the stager to the assigned journal address before each call. The projector sees the
  original entry slots and cannot read or change the storage address.
  [`EfStore.CommitOwnedAsync`](../Persistence/EntityFrameworkCore/Commits/EfStore.Owned.cs)
  passes the configured [`JournalProjection.Write`](../Persistence/EntityFrameworkCore/Commits/JournalMapping.cs)
  to `RowGroups` to add the staged rows to the same set-based command as the journal insert.
- [`IActorRowStager`](Contributions.cs) accepts a registered row through
  `void Stage<TRow>(TRow row) where TRow : notnull`. Each mapper or projector call gets a fresh stager.
  Only the calling thread can stage rows, and returning or throwing closes the stager.
  For contribution mappers, `EfStore.StageContributions` adds the rows to the actor's current EF context. Only the provider can save or commit.

**Known implementations**

- [`WorkflowContributionMappings.RecordedValueMapper`](../../../../engine/src/Persistence/EntityFrameworkCore/WorkflowContributionMappings.cs)
  *(cross-domain)* maps recorded values for worker turns and inline promotion.
- [`WorkflowContributionMappings.WorkflowOutputMapper`](../../../../engine/src/Persistence/EntityFrameworkCore/WorkflowContributionMappings.cs)
  *(cross-domain)* stages filtered terminal output with its finished checkpoint.
- [`InMemoryWorkflowContributions.WorkflowOutputMapper`](../../../../engine/tests/Persistence/InMemory.Testing/InMemoryWorkflowContributions.cs)
  *(cross-domain)* stages an immutable copy of the named output.
- [`InMemoryWorkflowContributions.RecordedValueMapper`](../../../../engine/tests/Persistence/InMemory.Testing/InMemoryWorkflowContributions.cs)
  *(cross-domain)* stages immutable recorded values for the reference store. The test host supplies both mappings
  to `ActorAdapter`, which binds only the types each actor declares.
- [`WorkflowJournalProjector`](../../../../engine/src/Persistence/EntityFrameworkCore/WorkflowJournalProjector.cs)
  *(cross-domain)* classifies workflow observations and gaps.
  [`WorkflowJournalMapping`](../../../../engine/src/Persistence/EntityFrameworkCore/WorkflowJournalMapping.cs)
  binds the projector and its playback row mappings for the composed store.
- [`ActorRowStager`](../Actors/Durable/ContributionBindings.cs)
  in `Elsa.Actors` implements the restricted row stager.

## Events

This package publishes no framework events. The host delivers inbox messages to the selected actor.
