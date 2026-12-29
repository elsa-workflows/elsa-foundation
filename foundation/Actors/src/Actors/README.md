# Elsa.Actors

The built-in actor runtime uses partition ownership to decide which worker may commit a batch.
Store authors implement `IActorOwnershipStore` in the same provider that checks the fences at commit.
See [ownership and membership](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Actors/EXTENSION_POINTS.md)
for the operations and defaults. The provider interface is experimental in 4.0 (`ELSAEXP001`).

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
