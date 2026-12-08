# DispatchWorkflow activity

This package supplies the authored `DispatchWorkflow` CLR contract. The
[Design feature](../Design/DispatchWorkflowDesignFeature.cs) provides the Published
child choices and contributes the exact child executable and provenance pin during
publication. Actor Foundation executes the pinned child through the Native engine.

Use the [classic compatibility instructions](../../../../../docs/contributing/workbench-compatibility-tests.md#classic-dispatch-and-called-workflow-control)
for the previous checkpoint and resumption runner. The [archived runtime guide](https://github.com/elsa-workflows/elsa-foundation/blob/ef70e5acd7fa8b07cfad4a6c0ca9a229a039f20a/essentials/src/Activities/DispatchWorkflow/Runtime/README.md)
documents the classic feature, delivery policy and recovery behavior.

## Initiative #3052 additions

The sections below describe what initiative #3052 added to this package (specs 1242, 1245 and 1255). They are written against the classic checkpoint and resumption runner. Issue #6664 records which of them the kernel runs.

### A target given by an expression (spec 1255)

A node whose compiled metadata carries `Elsa.DispatchWorkflow.ComputedTarget` has no pin. When the step runs, the
activity trims the value of `WorkflowDefinitionId` and resolves it with `DispatchTargetResolver`, the check publication
applies to a literal: exactly one live Published executable of that definition, in the parent execution's tenant or
published without a tenant, carrying the current input contract. The executable found is recorded in the dispatch
record the step commits, so retries, replay and delivery use that executable and never resolve again.

Example: the expression gives `acme-handle-order`. Version 3 is published when the step runs, so version 3 starts,
also when the parent was published while version 2 was live.

- **Not eligible.** The step faults with code `dispatch.target-not-eligible` before a dispatch record, start intent or
  child exists. The message gives the reason (`no-id`, `not-published`, `ambiguous`, `republish-needed`), the id cut to
  200 characters, and what to do. `not-published` reads the same for an unknown id, an unpublished workflow and one
  published only in another tenant. A null, or a value that is not text, is refused before the step runs by the value
  model's rule for a required input (`VF-ACT-004` for null).
- **Replaced before the child starts.** A computed target has no dependency edge. Its dispatch record carries
  `runtime.dispatch.targetResolvedAtRunTime`, and `ChildStartExecutor`, when it reads that durable record, starts the
  child with the start authority `CommittedDispatch` (without a dispatch store the start is an ordinary one and needs
  a live publication): the start dispatcher accepts it only from the `Pending` or `Started` record that names this
  child, this executable and this start context (a start delivered again after the child ran is answered from that
  child). So when the chosen version is replaced or unpublished between the
  step's commit and the delivery of the child start, the child still starts on the chosen version, and no other
  version is started. The record also keeps that executable from collection until the dispatch ends (ADR 0040).
- **Secrets.** `WorkflowDefinitionId` refuses a secret binding with reason `PersistedByActivity`: the id is written to
  the dispatch record and to fault messages.

### Outputs

Spec 1245 gives the activity three outputs: `ChildWorkflowExecutionId`, `Status` and `Output`. There is no `Result` output.

- `Status` is the outcome the dispatch selected: `Dispatched`, `Completed`, `Faulted`, `Cancelled` or `DispatchFailed`. Several outcomes can lead to the same node, and `Status` says which one ran.
- `Output` holds the completed child's named outputs as one JSON object (name to value), holding the committed values unchanged. No diagnostics capture setting truncates or redacts them.
  - It is `{}` after a faulted, cancelled or failed child, so no child data crosses (spec 100), and a member read gives `undefined`.
  - It is absent on `Dispatched`, so a capture leaves its variable unchanged.
  - Outputs that are sensitive, require encryption, or carry a redaction mode or a retention policy, and outputs not stored inline, are left out. That loss is declared on the `Output` contract (ADR 0046 V6). Each run that leaves one out reports the `dispatch.child-output-withheld` warning, whose `outputs` detail lists the names in ordinal order and never a value.
- The terminal status, the allow-listed fault and cancellation diagnostics, and the child-control transport stay in the stored activity result as `Terminal`. It is not an output, but the whole-result read still reaches it.

`BulkDispatchWorkflows` (spec 1242) implements the Workflows.Runtime contracts `IRuntimeStructuralActivity`, `IRuntimeActivityChildCompletionHandler` and the `IRuntimeAcceptsRescheduledFaultedChild` marker from the Activities domain; see [Elsa.Activities.Runtime EXTENSION_POINTS.md](../../Runtime/Elsa.Activities.Runtime/EXTENSION_POINTS.md).

### BulkDispatchWorkflows

Spec 1242 (`specs/1242-bulk-dispatch-workflows/`) adds `BulkDispatchWorkflows` (runtime type `Elsa.BulkDispatchWorkflows`): start one child workflow per item, optionally wait for all of them, and run a branch per child that ends.

- **Shape.** One input, `Items`, and three single slots. `Dispatch` holds one authored `DispatchWorkflow`, which says everything about the child: the target (pinned at publish like any dispatch, or resolved for each item when it is an expression), `Inputs` and `CorrelationId` (which read `variables.currentItem` and `variables.currentIndex`), `WaitForCompletion` and `CancelChildOnParentCancellation`. `ChildCompleted` and `ChildFaulted` are optional. Publish refuses an empty `Dispatch` slot, or one that holds anything else, with `BulkDispatch/DispatchSlot`.
- **Passes.** For each item the activity runs the `Dispatch` node once, under its own iteration id and with an iteration scope holding `currentItem` and `currentIndex`. Each run is an ordinary `DispatchWorkflow` execution, so dispatch identity, pinning, resume, cancellation, audit and recovery are unchanged. `Completed` runs `ChildCompleted` for that item; `Faulted`, `Cancelled` and `DispatchFailed` run `ChildFaulted`; `Dispatched` (the node did not wait) ends the pass. The activity completes with `Done` when every pass has ended, and at once for null or empty `Items`. A value that is not a collection faults it, as `ForEach` does.
- **Window and cap.** At most 16 passes are open at once; the next item's pass starts as one ends, in item order. A fire-and-forget pass ends straight away, so the window refills at once. More than 1,000 items fault the activity with `BulkDispatchCapExceeded` before anything is dispatched. Neither number is an author input (tuning: #5980; the cap is shared with the parallel ForEach in #5875). For more items, batch them: a sequential `ForEach` over batches, with one bulk dispatch per batch.
- **Faults.** The activity handles no child fault itself, so the workflow's incident strategy decides, for the `Dispatch` execution and for anything in a slot. Under the default Fault strategy the workflow faults. `ChildFaulted` is for children that ended badly, not for a fault of the `Dispatch` node itself (an undeclared child input, the nesting depth, an expression error).
- **ContinueWithIncidents.** The incident stays open and the other passes go on. The faulted pass keeps its place in the window, so 16 open incidents stall the activity. The activity keeps waiting for the faulted child, as `Sequence` does, so an operator ends the pass with `RescheduleActivity` of the faulted activity. `RetryFaultedActivity` is refused there (`NoBlockingIncident`), because the strategy opens the incident instead of waiting for intervention. When a slot holds a `Flowchart` or another composite that handles its own child faults, the fault is reported as the slot's direct child, so that is the activity to reschedule.
- **`DispatchFailed`.** It reaches `ChildFaulted` only when the `Dispatch` node waits. A fire-and-forget child that fails to start is not seen by the bulk activity.
- **Concurrent writes.** Passes run concurrently, so a variable write from `Dispatch` (an output capture) or from a slot gets publish warning `ValueFlow/ConcurrentWrite`, and a shared counter or list can lose updates. Record per-child results in the child workflow, or read them after the bulk activity. A result binding between two different children of the bulk node cannot tell which item's run it reads, so publish refuses it (`ValueFlow/EarlierProducerRun` or `ValueFlow/UnavailableProducer`). Bindings inside one slot keep their own rules.
