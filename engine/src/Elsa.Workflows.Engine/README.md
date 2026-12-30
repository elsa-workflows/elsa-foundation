# Elsa.Workflows.Engine

The workflow engine without a database.

- `Durable`: the inbox, the commits that only the owner of a run can make, timers, jobs and the journal. `Worker` is
  the owner; `WorkerMemory` is what it holds for one period of ownership.
- `Commit`: what a finished turn writes to the store, what a failed commit means, and the live replies to callers that wait for a turn's output.
- `Turns`: the order in which a workflow takes its waiting messages.
- `Ownership`: the local lease guard, which says until when a worker may start work without asking the database, and
  a partition as a worker holds it.
- `Jobs`: what the driver of a job in the worker's process hands back to the worker.
- `Starts`: a start that is handed to a worker in memory, with the receipt its caller awaits.
- `Actors`: the storage contract, and `IEngineStoreProvider`, with which a host selects its store. Nothing in this project
  uses ADO.NET, EF Core or a database driver
  ([ADR 0102](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/adr/0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md)).
- `Partitions`: which node owns which runs, how a run is loaded, and the hints that wake a node.
- `Nodes`: the schedule and lifetime of a node.

What is public: the storage contract in `Actors` and `Durable` (`IEngineStoreProvider`, `IEngineStore`, `IWorkerStore`,
experimental in 4.0), and the rows, messages, formats and errors that a store reads and writes. The worker, its turns,
the hosts and the partition balancing are internal. The stores in this repository reach them through
`InternalsVisibleTo`; a store written elsewhere cannot run the engine in 4.0.

## Cross-domain contributions

`IWorkerStore` inherits [`IActorOwnershipStore`](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Actors/EXTENSION_POINTS.md#partition-ownership-and-membership)
from `Elsa.Actors`. The same provider handles membership, ownership and the fenced commit.
`InMemoryStore` is the reference implementation and `WatchedStore` forwards calls to the selected provider.

`RootReads` implements the [actor reads](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#actor-reads-and-retention) from `Elsa.Actors.Core` for both providers.
It supplies `IActorReads`, `IActorParkInboxReads`, `IActorCommittedStateReads`,
`IActorCommittedRetirementReads` and `IActorSequencedJournalReads`, and the engine's own reads of outputs, playback and
recorded values. The rows come from `IReadStore`. `RecordedValues` holds the rules of recorded values. `RootRetention` implements `IActorRetentionPolicies` for both providers.

`ActorAdapter.ActorTurn` implements [`IRetainedRootResponseTurn`](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#retained-first-response)
from `Elsa.Actors.Core`. It stages a persisted root's first response with its checkpoint.

`ActorRowStager` implements `IActorRowStager` from [Elsa.Actors.Core](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#provider-mappings).
It accepts registered row types only on the thread running the mapper or projector and closes when the call ends.

The in-memory test host supplies `InMemoryWorkflowContributions.RecordedValueMapper` for `ActorValueRecord` and
`InMemoryWorkflowContributions.WorkflowOutputMapper` for `WorkflowOutputProjection`. The reference store binds the
declared types to their snapshot rules and mappers. It stages immutable copies in the same fenced batch as the checkpoint.
The store publishes them only after validating the whole batch and removes them when that creation is deleted.

[What the engine's packages do](https://github.com/elsa-workflows/elsa-foundation/blob/main/engine/README.md)
