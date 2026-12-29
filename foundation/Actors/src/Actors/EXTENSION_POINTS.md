# Built-in actor runtime extension points

## Overridable contracts

### Partition ownership and membership

A host selects one store. Its provider supplies both interfaces in `Elsa.Actors.Ownership`.
This package registers no separate ownership service. The provider checks the same epochs and
positions when it commits a batch. See [ADR 0105](../../../../docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md#one-ownership-checked-commit-per-batch).

[`IMembership`](Ownership/Ownership.cs) *(Feature contract — Elsa.Actors)* reports live nodes and free partitions.
A membership heartbeat announces liveness. Use the node heartbeat to renew the lease.

```csharp
ValueTask<ClusterView> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default);
```

[`IActorOwnershipStore`](Ownership/IActorOwnershipStore.cs) *(Feature contract — Elsa.Actors)* extends `IMembership`.
Implement it as part of the store to support partition transfer, recovery and release.
The interface is experimental in 4.0. Provider projects must opt in to `ELSAEXP001`.

```csharp
ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default);
ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default);
ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken cancellationToken = default);
ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default);
ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease,
    CancellationToken cancellationToken = default);
ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default);
ValueTask<OwnedLease> RetakeAsync(IReadOnlyCollection<PartitionFence> held, string node, TimeSpan lease, bool countDeaths,
    CancellationToken cancellationToken = default);
```

The default set operations call the single-partition operations in partition order. A failure can
leave earlier operations committed. By default, the partition count is unknown and node heartbeat
and retake throw `NotSupportedException`. A retake checks the previous owner and epoch of each held
partition. It counts a death only when requested.

**Known implementations** (cross-domain, workflow engine)

- [`IWorkerStore`](../../../../engine/src/Elsa.Workflows.Engine/Durable/Store.cs) inherits the ownership
  operations. [`InMemoryStore`](../../../../engine/src/Elsa.Workflows.Engine/Durable/InMemoryStore.cs)
  supplies them for the reference runtime. [`WatchedStore`](../../../../engine/src/Elsa.Workflows.Engine/Durable/Watchdog.cs)
  forwards the calls to the selected store.
- [`EfStore`](../../../../engine/src/Persistence/EntityFrameworkCore/EfStore.NodeLease.cs) supplies
  relational ownership for the embedded and server stores.

### Wake signals

[`IWakeSignal`](Ownership/IWakeSignal.cs) *(Feature contract — Elsa.Actors)* lets a provider
notify a partition owner after a write commits. The runtime listens for hints and keeps polling.
A hint can be lost or repeated, so receiving one never proves that a message exists.

```csharp
void Send(InstanceRef actor);
void Listen(Action<InstanceRef> woken);
```

[`PartitionRuntime`](../../../../engine/src/Elsa.Workflows.Engine/Partitions/PartitionRuntime.cs)
defaults to `IWakeSignal.InProcess()` from `Elsa.Actors`. Each signal calls its own listeners
synchronously and reaches only this process. Cross-process hints need a transport.
In Elsa 4.0, only providers in this repository can connect a transport to the runtime.
The interface is experimental and requires opting in to `ELSAEXP001`.
For protected root starts, [server hosting](../../../../engine/src/Persistence/Server/ServerHosting.cs)
uses [node signals](../../../../engine/src/Persistence/Server/NodeSignals.cs) when the reply relay
supports them and [PostgreSQL notifications](../../../../engine/src/Persistence/EntityFrameworkCore/PostgresWakeSignal.cs)
otherwise. Both transports use the default signal for local delivery.

## Implementable contributor interfaces

The runtime exposes no contributor interfaces. See the [actor contracts](../Core/EXTENSION_POINTS.md#implementable-contributor-interfaces)
for the optional turn capabilities.

## Events

This package publishes no framework events.
