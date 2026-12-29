# How a workflow executes

This walkthrough follows a published Native or Flowchart workflow from a Runtime API request to
a committed activity in History. It covers the workflow engine in Essentials
and the stock Workbench source configuration. See the
[published K13 default switch](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7231238178).

## From publication to History

```mermaid
flowchart LR
    D[Workflow version] -->|publish| X[Immutable executable]
    R[Execute request] -->|selects exact publication| X
    X --> A[Durable start admission]
    A --> I[Inbox]
    I --> T[Workflow turn]
    T --> C[Fenced commit]
    C -->|eligible messages| I
    C --> P[Retained run and History projection]
```

### 1. Publish an executable

Publishing compiles an authored workflow version into an immutable executable. The publication
binds that material to a serving slot. A running workflow keeps the material it started with
even after a later publication changes the slot.

### 2. Admit the start

A caller with workflow execution permission posts to
`/runtime/workflows/executables/{artifactId}/execute`. The retained Runtime route selects the live
publication in the shell's tenant, validates the workflow inputs and applies the start policy.

For a durable start, the workflow engine records the initial message and its execution identity.
The returned execution ID identifies that run. The admission result and the eventual workflow
outcome are separate. Read the instance to learn whether the run is still active or has ended.

#### A start beside an unpublish

An unpublish stops new starts on every host from the moment it is committed. A start that had already
read the publication at that moment counts as having arrived just before the unpublish:

- A start that records its run has the publication checked again as the run is recorded. It is refused
  with `409` and nothing is recorded.
- An Ephemeral run records nothing while it runs. It runs from the version the start read and ends
  normally, also when that version is removed in the meantime. If the run then has to be recorded,
  because it faults, waits or starts a background step, that record is refused: a run that waits answers
  `409`, and a fault is reported to the caller but not kept.

A start is in that position for as long as the host takes to validate its inputs and to ask the start
policy, and an Ephemeral run for as long as it runs without a record. An unpublish on the host that
receives the start is seen as soon as that host has applied it.

#### Retrying a start with an idempotency key

A client that may retry a start, for example after a timeout or a `429`, sends an
`idempotencyKey` in the Execute body:

```json
{ "inputs": { "orderId": 42 }, "idempotencyKey": "3f6c1a52-9d1e-4b7a-8c2f-61e0d5a4b9c7" }
```

- **Key format.** 1 to 128 visible ASCII characters, without spaces or control characters. Any other
  key is refused with `400`.
- **Scope.** The server derives the start's operation id from the tenant, the artifact in the route
  and the key. The same key on another artifact or in another tenant is a different start. Every
  caller in one tenant shares the key space of an artifact, users included, so use keys no other
  caller can guess, such as a UUID or a prefix of the client's own.
- **Retry.** A repeat with the same key and the same request answers `200` with
  `commandDispatchStatus: "Duplicate"` and the first run's `workflowExecutionId`. The `envelopeId`
  is the derived operation id and is the same on every attempt.
- **Different request.** A repeat with the same key that would start something else is refused with
  `409`, `commandDispatchStatus: "Rejected"` and `reason: "IdempotencyKeyConflict"`. Its
  `workflowExecutionId` is the derived operation id and names no run. The comparison covers the inputs, the
  correlation id, the selected publication and, when the token names a user (`UserId` claim), that user: a key another
  user already used answers this conflict. Inputs are compared exactly as sent, member order
  included, so send the same body on every attempt. A retry after the workflow was republished is
  also refused with `409`, either as this conflict or as a stale publication. Read the first run by
  listing instances when that happens.
- **Retention.** A key is remembered for the workflow engine receipt window, one hour by default.
  After that window, the same key starts a new run.
- **While the first attempt is in flight.** The attempts race for one receipt, and exactly one of
  them admits the run; every other attempt answers `Duplicate` with that run. An attempt can also
  end without an answer about the run: `429` with `Retry-After` when admission sheds it or its budget
  runs out; `409` with `reason` `NodeBusy` or `InboxFull` and no `Retry-After` when a node sheds a
  start it would run first on its own owner; or a `5xx`, such as `504`, when the outcome is unknown.
  Retry each of these with the same key.
- **Ephemeral workflows.** An inline start of an Ephemeral workflow keeps no durable receipt, so a
  key cannot be honoured there. Such a request is refused with `409` and
  `reason: "IdempotencyKeyRequiresDurableStart"`. Send Ephemeral starts without a key.

#### Allowing one active run

A workflow can name an activation strategy, such as `Singleton`. A start through the Execute API, an HTTP request, a
schedule, an event or a standalone trigger then carries a key, and the transaction that creates the run also claims that key in
`elsa_engine_exclusive_start`. A start whose key belongs to an active run is refused with `409`,
`commandDispatchStatus: "Rejected"`, `reason: "AlreadyRunning"` and the active run in `activeWorkflowExecutionId`. A schedule skips that time,
an event does not start the workflow, and a standalone trigger records the start as refused.

A run that another workflow starts is created together with its parent's turn, which must not fail because of the child. So it
claims its key in its own first turn, before the first step, and ends as faulted when another run holds the key.

Nothing releases the key when a run ends: the next start sees that the holder ended and takes the key over. See
[activation strategies](../website/docs/essentials/activation-strategies.md) for the rules and for writing your own.

### 3. Run and commit a turn

The owner reads the actor's committed state and eligible inbox messages. The Elsa workflow actor
invokes the Native execution model, which evaluates structured activities or Flowchart nodes.
Depending on the model state, it can finish an activity, follow an edge, or record a wait.

The workflow engine commits the turn under the current ownership fence. The commit records the new
state, consumed inbox messages, follow-up effects and journal entries together. A stale owner
cannot commit a turn. Eligible messages and due work drive later turns, including after a restart.
See the [ownership and fencing design](architecture/ownership-and-fencing.md).

### 4. Read the retained result

`GET /runtime/workflows/instances/{workflowExecutionId}` gives the authorized run's current status
and publication provenance. For per-activity evidence, read
`GET /runtime/workflows/instances/{workflowExecutionId}/history?name=ActivityCompleted` and follow
the continuation cursor when present. The retained Runtime API projects those entries from the
actor's committed journal. A completed step appears with its commit identity and sequence.
To read one of these entries again, append `/events/{historyEventId}` to the history path.
When a completion records selected outcomes, history includes their ordered JSON array in
`metadata["history.outcomeNames"]` if the encoded array is at most 2,048 characters. An explicitly
empty selection appears as `[]`. Read the activity execution details for the full recorded array.

The published release smoke starts a workflow through the API, checks the executable and publication,
waits for completion, then finds the committed `ActivityCompleted` and matching console output.
The [published release receipt](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7231238178)
records this path.

## Where the run is stored

| Host configuration | Workflow execution storage |
| --- | --- |
| Essentials SQLite and local Workbench | Embedded workflow engine with one process per database file. Persist the engine and platform database files together when replacing a container. |
| Essentials PostgreSQL and Workbench Compose from source | A dedicated PostgreSQL engine database, with separate module storage for definitions, publication material and identity. |

Use the [Essentials workflow execution settings](../docker/profiles/essentials/README.md#workflow-execution)
or [Workbench Compose persistence guide](../docker/compose/README.md#5-verify-postgres-persistence).
The [installed production journeys](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7231333589)
cover both providers.

## Start in the source

| Part | Source |
| --- | --- |
| Shell selection, provider and ownership wiring | [In-process engine hosting](../engine/src/Hosting/WorkflowsEngineHostingFeature.cs), [web composition](../modules/Workflows/src/Runtime/Hosting/WorkflowsRuntimeHostingFeature.cs) |
| Runtime routes | [`WorkflowsRuntimeApiFeature`](../modules/Workflows/src/Runtime/Api/Elsa.Workflows.Runtime.Api/Runs/WorkflowsRuntimeApiFeature.cs) |
| Published start and exact source selection | [`EnginePublishedRunDispatcher`](../engine/src/Hosting/EnginePublishedRunDispatcher.cs) |
| Elsa workflow turn | [Engine model](../engine/src/Model/README.md) |
| Ownership and durable commits | [Engine overview](../engine/README.md) |
| Retained History | [`EngineRuntimeHistoryReader`](../modules/Workflows/src/Runtime/Api/Elsa.Workflows.Runtime.Api/Runs/EngineRuntimeHistoryReader.cs) |

For workloads kept on the earlier runtime, see the
[pinned Full compatibility deployment record](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7232199720)
and the
[earlier scheduler walkthrough](https://github.com/elsa-workflows/elsa-foundation/blob/fbac64815d6c7fc25e9576ed6ba40bcba56af3ba/docs/how-a-workflow-executes.md).
[Program #4229](https://github.com/elsa-workflows/elsa-foundation/issues/4229) records the retirement and release evidence.
