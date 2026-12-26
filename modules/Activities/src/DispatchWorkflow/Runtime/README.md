# DispatchWorkflow activities

This package holds two activities, each one class written against `Elsa.Activities.Contracts`. The
[Design feature](../Design/DispatchWorkflowDesignFeature.cs) registers them. The
[workflow engine](../../../../../engine/src/Serving/README.md) starts, awaits and cancels the child runs.

## DispatchWorkflow

Starts a published workflow as a child run (`Elsa.DispatchWorkflow`). With `WaitForCompletion` off, the step completes
with `Dispatched` once the start is committed. With it on, the step waits, and its outcome is how the child ended:
`Completed`, `Faulted`, `Cancelled` or `DispatchFailed`. A waited child is cancelled with its parent.

- **Target.** `WorkflowDefinitionId` is a workflow reference. A literal is pinned when the parent is published, and the
  parent keeps that version until it is published again. An expression (spec 1255) starts the version published when the
  step runs, in the parent's tenant or published without a tenant. If there is not exactly one, the step faults.
- **Secrets.** The target, `Inputs` and `CorrelationId` are kept with the committed request, so none of them may be a
  secret reference.
- **Outputs** (spec 1245). `ChildWorkflowExecutionId`, `Status` (the outcome selected) and `Output` (the completed
  child's named outputs as one JSON object). `Output` is `{}` when the child did not complete. A dispatch that does not
  wait has no `Output`, so a capture of it leaves its variable unchanged.

## BulkDispatchWorkflows

[Spec 1242](https://github.com/elsa-workflows/elsa-foundation/tree/2e9945791/specs/1242-bulk-dispatch-workflows) adds `BulkDispatchWorkflows` (runtime type `Elsa.BulkDispatchWorkflows`): start one child workflow per item, optionally wait for all of them, and run a branch per child that ends.

- **Shape.** One input, `Items`, and three single slots. `Dispatch` holds one authored `DispatchWorkflow`, which says everything about the child: the target (pinned at publish like any dispatch, or resolved for each item when it is an expression), `Inputs` and `CorrelationId` (which read `variables.currentItem` and `variables.currentIndex`), and `WaitForCompletion`. `ChildCompleted` and `ChildFaulted` are optional. Publish refuses an empty `Dispatch` slot, or one that holds anything else, with `BulkDispatch/DispatchSlot`.
- **Passes.** For each item the activity runs the `Dispatch` node once, under its own iteration id and with an iteration scope holding `currentItem` and `currentIndex`. Each run is an ordinary `DispatchWorkflow` execution, so dispatch identity, pinning, resume, cancellation, audit and recovery are unchanged. `Completed` runs `ChildCompleted` for that item; `Faulted`, `Cancelled` and `DispatchFailed` run `ChildFaulted`; `Dispatched` (the node did not wait) ends the pass. The activity completes with `Done` when every pass has ended, and at once for null or empty `Items`. A value that is not a collection faults it, as `ForEach` does.
- **Window and cap.** At most 16 passes are open at once; the next item's pass starts as one ends, in item order. A fire-and-forget pass ends straight away, so the window refills at once. More than 1,000 items fault the activity with `BulkDispatchCapExceeded` before anything is dispatched. Neither number is an author input (tuning: #5980; the cap is shared with the parallel ForEach in #5875). For more items, batch them: a sequential `ForEach` over batches, with one bulk dispatch per batch.
- **Faults.** By default, the workflow's incident strategy applies to an item's Dispatch or slot steps. With **Retry failed items** enabled for a persisted run, a faulty step keeps its item pending while other items continue. Pending items keep their places in the window across a process restart. A child workflow that returns a named Faulted result still follows the `ChildFaulted` slot.
- **Selective retry.** Use workflow recovery to inspect the pending item selections. After repair, submit one selection token with an operation ID and a reason. Other pending or completed items keep their current state. The batch advances once all items finish.
- **`DispatchFailed`.** It reaches `ChildFaulted` only when the `Dispatch` node waits. A fire-and-forget child that fails to start is not seen by the bulk activity.
- **Concurrent writes.** Passes run concurrently, so a variable write from `Dispatch` (an output capture) or from a slot gets publish warning `ValueFlow/ConcurrentWrite`, and a shared counter or list can lose updates. Record per-child results in the child workflow, or read them after the bulk activity. A result binding between two different children of the bulk node cannot tell which item's run it reads, so publish refuses it (`ValueFlow/EarlierProducerRun` or `ValueFlow/UnavailableProducer`). Bindings inside one slot keep their own rules.
