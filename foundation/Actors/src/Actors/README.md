# Elsa.Actors

The built-in actor runtime uses partition ownership to decide which worker may commit a batch.
Store authors implement `IActorOwnershipStore` in the same provider that checks the fences at commit.
See [ownership and membership](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Actors/EXTENSION_POINTS.md)
for the operations and defaults. The provider interface is experimental in 4.0 (`ELSAEXP001`).

For an actor type, reference [Elsa.Actors.Core](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/README.md).
It contains the turn, ingress and read contracts and has no dependency on this runtime.
