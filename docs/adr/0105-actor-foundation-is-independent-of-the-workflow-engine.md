---
status: accepted
date: 2026-12-26
---

# Actor Foundation is independent of the Workflow Engine

Status: accepted (26 December 2026) by [owner decision](https://github.com/elsa-workflows/elsa-foundation/issues/7553#issuecomment-8104055353).
Supplements [ADR 0099](0099-clean-slate-execution-kernel.md#1-three-layers)
and [ADR 0102](0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md).
[Delivery and approval record](https://github.com/elsa-workflows/elsa-foundation/issues/7553).

## Context

ADR 0099 puts the runtime and durable actors below actor types. A workflow instance is one actor type.
Yet a counter actor today takes its turn contract from `Elsa.Workflows.Engine.Core`, where `IActorTurn.RecordValue`
knows about activity executions. `TurnCommitBuilder` carries recorded values and terminal outputs, and the EF store's
`RowGroups` writes activity playback as it appends the journal. Moving the entities alone would leave all three dependencies.

ADR 0102 requires one model for the engine store. It does not require the code that fences a turn to understand an activity.

## Decision

### The engine depends on actors

Put the built-in foundation under `foundation/Actors`. A non-workflow actor implements `IActorType` against
`Elsa.Actors.Core` alone. Put this package in `foundation/Actors/src/Core` under
[framework §2.2](../../.specify/memory/constitution-framework.md). The contracts, `Elsa.Actors`, `Elsa.Actors.Hosting` and the actor persistence adapters
have no direct or transitive dependency on an `Elsa.Workflows.*` project or package.
The engine under `engine/` supplies its actor types and composes the host.
An execution model can use the [foundation contract](../architecture/foundation-contract.md) without the built-in
worker or EF. Keep workers and writers internal. Split projects only for real consumers or optional dependencies ([ADR 0103](0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md)).

| Actor Foundation owns | Workflow Engine owns |
|---|---|
| Partitions, leases, activation, wake-ups and ownership fencing | Execution models, definitions, versions and activities |
| Actor identity, tenant, revision, lifecycle, opaque type data, state and result | Interpretation of that state, workflow status and named terminal outputs |
| Inbox, delivery order, deduplication, timers, jobs, subscriptions and recovery | Reconstructing waits from workflow state, published triggers and executable protection |
| Due messages and delivery to actor addresses | Choosing which workflow a schedule or publication starts |
| Journal order, actor listing and generic deletion mechanics | Activity playback and gaps, workflow search keys, recorded values, retention policy for those values and read audit |

Keep `InstanceEntity` as the one state row. Existing `Model` and
`Definition` columns can carry opaque identifiers without the foundation resolving a workflow definition. A schedule
actor that only sends to actor addresses need not know about workflows. Do not install workflow bindings for it.

### A separate capability for data contributed by an actor

Keep `IActorType.TurnAsync(IActorTurn, CancellationToken)`. A counter receives only the ordinary turn. An actor type
that declares contributions also requires the following capability from that invocation.

```csharp
public interface IActorContributionSink
{
    void Add<T>(T data) where T : notnull;
}
```

An actor registration lists its contribution types and each type's write rule. The host checks these declarations
against the actor key and selected provider before accepting work. Require exactly one mapper per declared combination.
Reject unknown actors, undeclared bindings, duplicate or missing support, and providers that cannot supply the capability.
An actor with no declarations needs no sink or mapper.

The invocation object for a declaring actor implements both interfaces. `WorkflowActor` requires the current
`IActorTurn` to implement `IActorContributionSink`. It must fail if that capability is missing. Reject nulls and
undeclared types, including mismatches between the declared generic type and the supplied data. Close the sink
on return, cancellation or failure. A retained sink cannot append to a sealed batch or to a later invocation.
Buffer only data, with no callbacks, database handles or actor-supplied storage coordinates.

### What causes a write

The engine retains `ITurn.RecordValue` as a required member without a default implementation. Remove
`IActorTurn.RecordValue`. Keep `ITurn.RecordOutput` in the engine and remove `IActorTurn.RecordOutput` when
the workflow adapter takes over named output filtering. The actor still ends with an opaque result. The caller
and parent receive the full result and the child notice retains its metadata.

| Data | Rule |
|---|---|
| Recorded value or omission status | Requires a durable checkpoint. Neither write-free completion nor a short wait in memory may discard it. The engine owns capture, search, expiry, deletion and read audit under [ADR 0100](0100-a-run-records-the-values-of-its-steps-when-asked.md). |
| Named terminal output | Project only on an otherwise durable, eligible finished turn. Never force a write for this projection alone. Preserve write-free completion under FC-2. |
| Retained first response | Keep `IRetainedRootResponseTurn` as a separate delivery capability for a qualified, already persisted root. Preserve first-wins, proof of birth, and survival after retirement. Stage the response in the same commit, including the existing terminal case with no payload. |
| Playback | Derive it from sequenced journal entries during a commit. An actor cannot submit playback through `Add<T>`. |

### One ownership-checked commit per batch

The built-in foundation keeps ADR 0102's ownership, delivery, commit and read operations together in one provider.
The workflow-facing `IEngineStore` adds publication, prepared starts and schedule policy. Worker turns and inline
promotion use the same validation and batch construction. Both paths must carry contributions through their
respective shape checks. The restricted shared inline commit cannot write them. Its `IsAtomicInline` check must
decline any nonempty contribution set before writing, so durable admission can take the start. Test this fallback
with both a recorded value and a projected output. Never silently omit a contribution from a committed turn.

1. The foundation orders contributions within each turn and supplies the trusted tenant, exact reference, revision
   and commit clock. Preserve the existing one-based value ordinal within a revision. Interleaving another contribution
   type must never renumber values. Compute expiry from the fenced recording time.
2. The provider stages actor rows and invokes the registered workflow mappers inside its existing transaction.
   The recorded-value mapper stages `RecordedValueEntity` rows. The journal projector derives activity history and gaps
   synchronously from journal entries **after** sequencing. Only the provider can save, fence or commit.
3. Only the provider checks ownership and commits the batch. State, inbox acknowledgements, sends, journal and
   contributions succeed or roll back together. If the commit succeeds but its reply is lost, the existing revision
   and delivery rules prevent a second write on retry.

Keep published-start protection on ADR 0102's shared-database or two-step path. The turn guarantee does not create
a distributed transaction.

### How a provider stages workflow data

Expose two provider extension points in `Elsa.Actors.Core`. Their callers are the selected store's internal writers.
They grant no cross-domain access to internals.

- `IActorContributionMapper<T>` receives the declared data and a read-only envelope with the foundation's coordinates,
  fenced time and ordinal. The workflow implementation maps recorded values and eligible outputs.
- `IActorJournalProjector` receives the ordered journal rows with their assigned positions, including gaps. The
  workflow implementation classifies them into playback candidates, scope rows and invalid marks. Preserve the
  existing set-based write and ordering when moving this classification out of `RowGroups`.

Both receive a provider-owned, batch-scoped `IActorRowStager` with only `Stage<TRow>(TRow row)`. It accepts data
for registered row types and rejects calls after staging ends. Workflow bindings supply the row mappings. Only the
provider translates staged rows into EF changes or set-based statements inside its current transaction. The handle
exposes no connection, context, SQL, save or commit operation. Remove the recorded-value mapper's separate
`SaveChangesAsync` when routing values through this writer.

Register the workflow bindings in the in-memory conformance host too. Its provider stages immutable copies alongside
the candidate actor state, validates the entire batch and publishes both together only after the ownership check.
A rejected batch publishes neither. A simulated lost response after publication must leave exactly one copy on retry.
Exercise this through the same declared types as the relational stores, including turns with no values. A counter-only
host does not register these workflow mappings.

### Two fixed deployments

| Host | Model and migrations per relational provider |
|---|---|
| Elsa | `EngineDbContext` composes actor and workflow mappings. Keep the engine's migration set, history, store marker and table names. Never also run actor-only migrations. |
| Actors alone | A distinct context includes only actor mappings. Its own migration set, history and store identity serve a separate store. No workflow registration or tables are required. |

Use module `Engine`, history module `ElsaEngine`, table `__EFMigrationsHistory_ElsaEngine` and marker
`elsa_engine_store_version` for Elsa. The standalone `Actors` module uses history module `ElsaActors`, table
`__EFMigrationsHistory_ElsaActors` and marker `elsa_actor_store_version`. It stores actor state and terminal status.
A caller or parent receives the opaque result through normal delivery. There is no separate retained root result or
`elsa_engine_workflow_output` table in the standalone store.

Select the deployment before migration. `EngineDbContext` explicitly applies both sets of mappings. Share neutral
provider helpers only where they cannot introduce workflow entities into the actor model. Preserve the historical
entity name used by `EngineStorePrecondition` to find the version marker in existing migration models, even if its CLR
type moves. Keep identifiers, wire formats, snapshots and migration history unchanged. Never use CLR type names as
persisted discriminators.

Register design-time factories in `tools/ef/Elsa.EntityFrameworkCore.Tooling`. Exclude the standalone store from
default shared-database migration runs. Startup, migration commands and generated scripts check for the other
deployment's marker and history in the selected schema before any write, including history-table creation. Either
foreign table is sufficient to refuse, even if the expected tables are absent or both identities are present. Both hosts retain migrate-or-refuse startup,
version checks and worker-index validation. Switching deployments in place is unsupported.

The [4.0 schema policy](../../tools/ef/README.md#schema-changes-for-40) also covers actor migrations.
Standalone actor migrations remain [deferred until after 4.0](https://github.com/elsa-workflows/elsa-foundation/issues/7689).
Keep the engine migrations separate and the schema guard enabled.

## Consequences and acceptance

This costs a second migration lineage and provider tests for both deployments. In exchange a counter can run without
workflow assemblies or tables. This does not promise a separately supported product or qualify a new provider.
Two independent saves would make an acknowledged turn possible without its recorded values. An asynchronous projection
would change when reads see the result. Neither is part of this extraction.

Follow the [review conditions and sequencing](https://github.com/elsa-workflows/elsa-foundation/issues/7553#issuecomment-8104873151).
Prove recorded values before generalizing. Move each workflow concern out before moving
the code that depends on it. Keep the dependency direction intact throughout the extraction.

- Reject missing, duplicate and unauthorized bindings and use outside the turn. On worker and inline paths, inject
  failure after staging both row sets, stale ownership and a lost commit response. Verify all rows on retry.
- Check the project graph, restored package graph and standalone host output. Start a counter using actor
  registration alone, inspect the installed tables, send twice with the same delivery identity and restart with a timer
  pending. Verify one increment per delivery. Exercise cancellation, jobs, recovery, ownership transfer and the
  same reference in two tenants.
- On SQLite, PostgreSQL, SQL Server and MySQL, verify clean creation, wrong-store refusal without mutation,
  pending migrations, markers and worker indexes. Compare the composed model to the unchanged snapshots and open
  a pre-extraction database. Re-run Native and Flowchart restart, replay, output, playback, audit and isolation
  checks against the composed host.
- Compare the same workloads and batch sizes before and after, including commands, round trips and throughput. Compare
  [seed digests and mutation coverage](../../engine/tests/README.md#before-and-after-a-refactor). Record the baseline
  and results with the delivery evidence and investigate regressions before integrating.
