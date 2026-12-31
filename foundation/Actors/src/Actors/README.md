# Elsa.Actors

The built-in actor runtime uses partition ownership to decide which worker may commit a batch.
Its public types support host and storage integrations and are experimental in 4.0 (`ELSAEXP001`).
Actor authors can use `Elsa.Actors.Core` without opting in.

`IWorkerStore` extends `IActorOwnershipStore`. Store authors implement both in the provider that checks
the fences at commit. See [ownership and membership](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Actors/EXTENSION_POINTS.md)
for the operations and defaults.
The store contract includes rows, messages, formats and errors. `InMemoryStore` is the reference implementation.
`WatchedStore` forwards calls to the selected provider. The worker, its turns, `DurableHost` and partition balancing are internal.

`Durable` contains `Worker` and `WorkerMemory`, the state a worker holds for one period of ownership.
`Turns` orders waiting messages and decides which turns end before the actor type is asked.
`Inbox` holds the messages an owner has in memory and tracks how far it has polled its partitions. `Instances` keeps the
instances an owner has in memory, each under its id as written, and picks the ones to evict. `Starts` and `Jobs` handle in-process handoffs.
`Jobs` also has the gate that a stopping host closes so that no further job enters its body, and `JobHandover`, which puts the
outcome of a job in the owner's process in one order with the job's deadline and its withdrawal.
`Commit` handles writes, failures and live replies. `Ownership` guards leases and decides what the answer to a node's
heartbeat asks of a worker (`HeartbeatAnswer`; `HeartbeatAnswers` keeps the one that waits for the next pass). `PartitionClaims` keeps the partitions a worker claims without holding them (pending, or being taken) and which of them are given up. `RetakeAfterReset` keeps the retake by which a worker of several partitions takes back those it still wants after it reset its memory, and what it gives up while that retake is in flight. `Partitions` loads actors and routes wake hints, and `Nodes` manages the lifetime of a node.

`ActorAdapter.ActorTurn` implements [`IRetainedRootResponseTurn`](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#retained-first-response),
staging a persisted root's first response with its checkpoint.
`ActorRowStager` implements [`IActorRowStager`](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#provider-mappings).
It accepts registered row types only on the thread running the mapper or projector and closes when the call ends. See [ADR 0105](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md).

The built-in providers use the experimental `IWakeSignal` interface (`ELSAEXP001`) to tell an owner
that its partition may have work.
Use `IWakeSignal.InProcess()` for listeners in one process. The owner still polls if a hint is lost.

Inside the runtime, `InstanceRef` in `Elsa.Actors.Addressing` locates an actor by partition.
`CreationAddress` pairs its id with a creation number. Zero denotes a legacy address without a specific creation.
Actor types use the opaque `ActorRef` instead.

Providers use `InboxKey` in `Elsa.Actors.Storage` to identify a delivery by its ID, scope and event match.
Use `Ticket` and `JobResult` to derive a job’s keys from its actor, creation, job key and generation.
These keys belong to the store. Actor types see opaque handles.

Store providers report failures through `StoreException` in `Elsa.Actors.Storage`.
`Failure` distinguishes an unknown outcome, a transient failure, a definite refusal and an expired transaction window.
`StoreFormatException` reports an unreadable store format as a definite failure.

Store providers use `DurableKeyJson` in `Elsa.Actors.Storage` to preserve opaque keys in JSON.
It keeps unpaired UTF-16 surrogates intact and distinguishes property names beginning with `~` from encoded keys.

For an actor type, reference [Elsa.Actors.Core](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/README.md).
It contains the turn, ingress and read contracts and has no dependency on this runtime.
