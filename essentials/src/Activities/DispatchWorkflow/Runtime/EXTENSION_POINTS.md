# Extension points for DispatchWorkflow

The [DispatchWorkflow Design feature](../Design/DispatchWorkflowDesignFeature.cs)
registers the workflow options and the publication pin contribution. The authored
CLR class retains its input, result and outcome contracts. Actor child delivery is
owned by the [workflow kernel host](../../../Workflows/Runtime/KernelHost/EXTENSION_POINTS.md).

The [pinned classic extension catalog](https://github.com/elsa-workflows/elsa-foundation/blob/ef70e5acd7fa8b07cfad4a6c0ca9a229a039f20a/essentials/src/Activities/DispatchWorkflow/Runtime/EXTENSION_POINTS.md) documents the older
checkpoint, post-commit delivery and called-workflow control contracts.

## Initiative #3052 additions

Bulk Dispatch uses the registered composite contract. The called-workflow transport entries describe the classic checkpoint and resumption runner. Issue #6664 records the kernel coverage.

### `BulkDispatchWorkflows`

The registered composite (spec 1242) exposes no replaceable service. Its activity-owned contracts are the `BulkDispatchWorkflows.Dispatch`, `.ChildCompleted` and `.ChildFaulted` single child slots, the `Done` outcome, and the per-pass variables `currentItem` and `currentIndex`. The item index is the tag on each child activation. The registered state keeps the input, next item, ended passes and the passes already routed to a slot. The incident strategy handles child activity faults unless the author enables selective retry. The design-side structure handler and slot validator are in [the design catalog](../Design/EXTENSION_POINTS.md).

A target given by an expression (spec 1255) has no retained pin. The activity resolves the version published when the step runs and writes `runtime.dispatch.targetResolvedAtRunTime` on the dispatch record. `ChildStartExecutor` then starts the child under the start authority `CommittedDispatch`, which the start dispatcher grants only to the `Pending` or `Started` record that names this child, executable and start context; a start delivered again after the child ran is answered from that child. That start also may use the exact child after its source is replaced or unpublished, and passes the same runtime start policies and depth limit. A literal target keeps the version pinned when the parent was published and starts through the parent's dependency edge.
