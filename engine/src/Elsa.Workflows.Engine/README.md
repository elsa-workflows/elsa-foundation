# Elsa.Workflows.Engine

The workflow engine without a database.

`Actors` contains the engine store contract, workflow starts, events, schedules, reads and retention.
`Durable` holds job worker settings and protected start rules. Nothing in this project uses ADO.NET, EF Core
or a database driver ([ADR 0102](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/adr/0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md)).

A host selects its store through `IEngineStoreProvider`. The `IEngineStore` it creates is experimental
in 4.0 (`ELSAEXP001`). [Elsa.Actors](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Actors/README.md)
supplies `IWorkerStore` and the built-in workers. A store written outside this repository cannot run the engine in 4.0.

## Cross-domain contributions

`RootReads` delegates the six shared [actor read interfaces](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#actor-reads-and-retention)
to `ActorReads` in `Elsa.Actors`. These are `IActorReads`, `IActorParkInboxReads`, `IActorCommittedStateReads`,
`IActorCommittedRetirementReads`, `IActorSequencedJournalReads` and `IActorLabelCounts`. The engine's `IReadStore` opens those
reads and supplies terminal outputs, playback and recorded values. `RecordedValues` holds the rules for those values.
`RootRetention` implements `IActorRetentionPolicies` for both providers.

The in-memory test host supplies `InMemoryWorkflowContributions.RecordedValueMapper` for `ActorValueRecord` and
`InMemoryWorkflowContributions.WorkflowOutputMapper` for `WorkflowOutputProjection`. The reference store binds the
declared types to their snapshot rules and mappers. It stages immutable copies in the same fenced batch as the checkpoint.
The store publishes them only after validating the whole batch and removes them when that creation is deleted.

[What the engine's packages do](https://github.com/elsa-workflows/elsa-foundation/blob/main/engine/README.md)
