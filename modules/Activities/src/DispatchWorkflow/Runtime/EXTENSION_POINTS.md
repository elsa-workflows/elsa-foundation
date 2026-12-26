# Extension points for DispatchWorkflow

The package exposes no replaceable service. Its two activities are registered by the
[Design feature](../Design/DispatchWorkflowDesignFeature.cs), and the
[workflow kernel host](../../../../../engine/src/Runtime/KernelHost/EXTENSION_POINTS.md) owns the child runs.

`BulkDispatchWorkflows` (spec 1242) is a composite with the single child slots `BulkDispatchWorkflows.Dispatch`,
`.ChildCompleted` and `.ChildFaulted`, the `Done` outcome, and the per-pass variables `currentItem` and `currentIndex`.
The structure handler and the slot validator are in [the design catalog](../Design/EXTENSION_POINTS.md).
