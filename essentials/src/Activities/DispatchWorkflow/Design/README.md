# DispatchWorkflow design module

This module owns DispatchWorkflow authoring-time integration. It supplies definition dropdown options and resolves a statically authored workflow definition to the exact accessible live Published executable pin embedded in the parent executable. It also owns the design side of `BulkDispatchWorkflows` (spec 1242): its slot structure and the check on its `Dispatch` slot.

## Cross-domain contributions

`DispatchPinSource` is a DispatchWorkflow-owned implementation of Publishing's generic `IExecutableCompilationSource` contract. It admits a child published in the publication tenant or without a tenant, requires one upgraded Published child artifact, validates statically knowable child inputs, and contributes both the node pin metadata and exact child artifact ID/hash dependency edge. `DispatchWorkflowDesignFeature` registers the source; it does not register an event handler or alter the generic compiler.

Publishing owns the named `ExecutableCompilationCollecting` event, its single `CollectExecutableCompilation` aggregating handler, deterministic source ordering, ownership stamping, and conflict validation. This keeps DispatchWorkflow-specific resolution in this module while preserving Publishing as the sole owner of compilation fan-in and canonical dependency hashing. See the [Publishing extension catalog](../../../Workflows/Publishing/Elsa.Workflows.Publishing/EXTENSION_POINTS.md#executable-compilation-fan-in).

### A target given by an expression (spec 1255)

A `WorkflowDefinitionId` that is a literal is pinned as described above. One that is an expression is a computed
target: `DispatchPinSource` contributes no pin, no dependency and no input check for it, only the node metadata
`Elsa.DispatchWorkflow.ComputedTarget`, and the activity resolves the workflow when the step runs. Both paths apply the
check in `DispatchTargetResolver` (Runtime module) to the same candidates: the live publications of that one
definition, published in the parent's tenant or without a tenant.

`DispatchComputedTargetValidator` is a DispatchWorkflow-owned `IDraftValidator`. For every `DispatchWorkflow` node with
a computed target it reports the warning `DispatchWorkflow/ComputedTarget` at the input. The text says what the author
takes on: the expression can start any workflow published in the tenant, the version published when the step runs is
the one that starts, and nothing about the workflow or its inputs is checked at publication. The same sentence, in
short, is the input's description in the editor. A warning blocks neither saving nor publishing.

`BulkDispatchWorkflowsStructureHandler` is a DispatchWorkflow-owned implementation of Workflows Design's `IActivityStructureHandler` contract. It projects, replaces, compiles and remaps the `Dispatch`, `ChildCompleted` and `ChildFaulted` slots and declares `currentItem` and `currentIndex` as iteration variables. Its result and time facts say that the three children run concurrently across item passes, so publish refuses a result binding between two of them and warns about a variable written from them. A `DispatchWorkflow` inside the `Dispatch` slot is pinned by `DispatchPinSource` like any other, or resolved when its pass runs when its target is an expression.

`BulkDispatchSlotValidator` is a DispatchWorkflow-owned implementation of Design Validations' `IDraftValidator` contributor seam (fan-in event `DraftValidating`, aggregated by `ExecuteValidations`). It reports `BulkDispatch/DispatchSlot` when a bulk node's `Dispatch` slot is empty or holds anything other than one `DispatchWorkflow`; like every Draft error it does not block saving, and the promotion gate refuses to publish. `DispatchWorkflowDesignFeature` registers these contributions.

The design module references the DispatchWorkflow runtime contract assembly. The runtime module does not reference Design.

Workflow-definition construction activities and Studio editors are intentionally outside this module's #677 scope. Studio support is tracked in a separate task.
