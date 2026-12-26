---
status: proposed
date: 2026-12-26
---

# Actor Foundation is independent of the Workflow Engine

Status: proposed (26 December 2026). Supplements [ADR 0099](0099-clean-slate-execution-kernel.md#1-three-layers)
and [ADR 0102](0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md).
[Delivery and approval record](https://github.com/elsa-workflows/elsa-foundation/issues/7553).

## Context

ADR 0099 puts the runtime and durable actors below actor types. A workflow instance is one actor type.
Yet a counter actor today takes its turn contract from `Elsa.Workflows.Engine.Contracts`, where `IActorTurn.RecordValue`
knows about activity executions. `TurnCommitBuilder` carries recorded values and terminal outputs, and the EF store's
`RowGroups` writes activity playback as it appends the journal. Moving the entities alone would leave all three dependencies.

ADR 0102 requires one model for the engine store. It does not require the code that fences a turn to understand an activity.

## Proposed decision

### The engine depends on actors

Put the built-in foundation under `foundation/Actors`. A non-workflow actor implements `IActorType` against
`Elsa.Actors.Contracts` alone. The built-in runtime, hosting and persistence adapters depend on no `Elsa.Workflows.*`
project or package, directly or transitively. The engine under `engine/` supplies its actor types and composes the host.
Keep the [foundation contract](../architecture/foundation-contract.md) replaceable: an execution model needs neither
the built-in worker nor EF. Keep workers and writers internal; split projects for real consumers or optional dependencies,
not per concern ([ADR 0103](0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md)).

| Actor Foundation owns | Workflow Engine owns |
|---|---|
| Partitions, leases, activation, wake-ups and ownership fencing | Execution models, definitions, versions and activities |
| Actor identity, tenant, revision, lifecycle, opaque type data, state and result | Interpretation of that state, workflow status and named terminal outputs |
| Inbox, delivery order, deduplication, timers, jobs, subscriptions and recovery | Reconstructing waits from workflow state, published triggers and executable protection |
| Due messages and delivery to actor addresses | Choosing which workflow a schedule or publication starts |
| Journal order, actor listing and generic deletion mechanics | Activity playback and gaps, workflow search keys, recorded values, retention policy for those values and read audit |

Classify by behavior, not file. For example, keep `InstanceEntity` as the one state row. Existing `Model` and
`Definition` columns can carry opaque identifiers without the foundation resolving a workflow definition. A schedule
actor that only sends to actor addresses need not know about workflows. Do not install workflow bindings for it.

### One turn, one commit

Keep ADR 0102's ownership, delivery, commit and reads together in one provider. Extend the commit batch with an ordered
collection of typed data contributions per turn. The actor type supplies values, not callbacks, SQL or a transaction.
The host binds each allowed contribution type to its actor type and provider at composition time. Reject missing or
ambiguous bindings at startup and reject an unexpected contribution before committing any part of the batch.

For the first proof, move the recorded-value data and capture policy to the workflow side. The workflow actor contributes
the approved value or omission status. The foundation supplies the actual tenant, actor reference, revision, time and
ordinal. The workflow adapter maps these to `RecordedValueEntity` in the existing batch writer. It cannot select another
actor or commit independently. Keep reads, expiry, deletion and access auditing under [ADR 0100](0100-a-run-records-the-values-of-its-steps-when-asked.md).

The provider checks ownership and commits state, inbox acknowledgements, outgoing messages, journal and contributions
in the same transaction. Losing ownership or failing any write leaves none of them committed. A retry uses the existing
revision and deduplication rules, not a second delivery channel. Test failure after staging both kinds of rows and
recovery after a committed response is lost. Neither case may leave a missing or duplicate value.

Keep playback synchronous: the workflow adapter derives it from the ordered journal entries in that batch, including
gaps. Do not record a second source of truth. Keep published-start protection on ADR 0102's shared-database or two-step
path; the turn guarantee does not create a distributed transaction.

### Two fixed deployments, not two saves

| Host | Model and migrations per relational provider |
|---|---|
| Elsa | `EngineDbContext` composes actor and workflow mappings. Keep the engine's migration set, history, store marker and table names. Never also run actor-only migrations. |
| Actors alone | A distinct context includes only actor mappings. Its own migration set, history and store identity serve a separate store. No workflow registration or tables are required. |

Choose the deployment before migration. Reject the wrong store identity before writing; switching deployments in place
is not an upgrade path. Do not vary one snapshot with runtime flags. Both hosts retain migrate-or-refuse startup,
version checks and worker-index validation. A mapping move must show no relational change to the composed store.
Preserve persisted identifiers and wire formats; do not use CLR type names as new discriminators.

## Consequences and acceptance

This costs a second migration lineage and provider tests for both deployments. In exchange a counter can run without
workflow assemblies or tables. This does not promise a separately supported product or qualify a new provider.
Two independent saves would make an acknowledged turn possible without its recorded values. An asynchronous projection
would change when reads see the result. Neither is part of this extraction.

Before production changes, approve the dependency direction, contribution contract and two deployment identities.
Prove recorded values before generalizing. Move each workflow concern out before moving the code that depends on it;
never introduce a temporary reference from actors back to workflows.

- Check the project and restored package graphs. Start a counter using actor registration alone, inspect the installed
  tables, send twice with the same delivery identity, restart with a timer pending and verify one increment per delivery.
  Exercise stale owners, cancellation and the same reference in two tenants.
- On each supported provider test clean creation, startup refusal and the composed migration path. Re-run Native and
  Flowchart restart, replay, output, playback, audit and isolation checks against the composed host.
- Compare the same workloads and batch sizes before and after, including commands, round trips and throughput. Record
  the baseline and results with the delivery evidence; investigate regressions before integrating.