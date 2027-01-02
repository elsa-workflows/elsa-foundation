# Elsa.Actors.Persistence.EntityFrameworkCore

The workflow host uses this package for relational actor storage. `ActorInbox` handles direct delivery
and operator commands. `ActorReadStore` reads actor snapshots. `EfStore` implements the experimental
`IWorkerStore` contract (`ELSAEXP001` in 4.0). Its ownership part is `Ownership/EfActorOwnershipStore`: it takes, retakes
and releases partitions and writes the node heartbeat. `EfStore` checks that ownership when a worker commits.
`Admissions/AdmissionPressureRefresh` reads from the database what the admission pressure of a host needs, and
`Admissions/EfDueBacklogStore` measures how much is due in a partition's inbox. `Commits/EfWorkerReads` reads what a worker
polls and loads between its commits.

`Commits/SelfRows`, `Commits/JobRows` and `Commits/ChildRows` encode and decode what a workflow's owner writes to its inbox: a
workflow's messages to itself and its timers, a background job's ticket, deadline and result, and the messages between a workflow
and its children. `Commits/CreatorRows`, `OperatorRows` and `DirectRows` decode the first message, commands and messages from
outside, whose envelopes `RootAdmissionWire` and `OperatorEnvelope` in `Elsa.Actors` define. `Commits/InboxRows` chooses among all
of them but `CreatorRows` when a row is decoded.

The public provider types share the same experimental status as the store contract.
The host supplies contribution mappings and a journal projection. The provider assigns journal positions
and saves the staged rows with the actor checkpoint in one transaction. Only the provider can commit.

Install the composed store through the engine's `Engine` EF module. Actor authors need only `Elsa.Actors.Core`.
See [ADR 0105](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md).
