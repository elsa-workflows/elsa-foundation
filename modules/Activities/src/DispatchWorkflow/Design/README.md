# DispatchWorkflow design module

This module owns DispatchWorkflow authoring-time integration. It supplies definition dropdown options and checks literal child inputs when the parent is published. It also owns the design side of `BulkDispatchWorkflows` (spec 1242): its slot structure and the check on its `Dispatch` slot.

## Cross-domain contributions

Publishing pins the workflow that a literal `WorkflowDefinitionId` names, because the input is declared as a workflow
reference (see `IExecutableCompilationSource` in the
[Publishing extension catalog](../../../../Workflows/src/Publishing/Elsa.Workflows.Publishing/EXTENSION_POINTS.md#executable-compilation-fan-in)).
`DispatchInputsCheck` is this module's source in the same fan-in. It checks the literal `Inputs` of every
`DispatchWorkflow` node against that workflow's input contract, so a wrong name or value is refused when the parent is
published. It contributes no metadata and no dependency.

A `WorkflowDefinitionId` given by an expression (spec 1255) is not pinned or checked: the version published when the step
runs is the one that starts.

`DispatchComputedTargetValidator` is a DispatchWorkflow-owned `IDraftValidator`. For every `DispatchWorkflow` node with
a computed target it reports the warning `DispatchWorkflow/ComputedTarget` at the input. The text says what the author
takes on: the expression can start any workflow published in the tenant, the version published when the step runs is
the one that starts, and nothing about the workflow or its inputs is checked at publication. The same sentence, in
short, is the input's description in the editor. A warning blocks neither saving nor publishing.

`BulkDispatchWorkflowsStructureHandler` is a DispatchWorkflow-owned implementation of Workflows Design's `IActivityStructureHandler` contract. It projects, replaces, compiles and remaps the `Dispatch`, `ChildCompleted` and `ChildFaulted` slots and declares `currentItem` and `currentIndex` as iteration variables. Its result and time facts say that the three children run concurrently across item passes, so publish refuses a result binding between two of them and warns about a variable written from them. A `DispatchWorkflow` inside the `Dispatch` slot is pinned and checked like any other.

`BulkDispatchSlotValidator` is a DispatchWorkflow-owned implementation of Design Validations' `IDraftValidator` contributor seam (fan-in event `DraftValidating`, aggregated by `ExecuteValidations`). It reports `BulkDispatch/DispatchSlot` when a bulk node's `Dispatch` slot is empty or holds anything other than one `DispatchWorkflow`; like every Draft error it does not block saving, and the promotion gate refuses to publish. `DispatchWorkflowDesignFeature` registers these contributions.

The design module references the DispatchWorkflow runtime contract assembly. The runtime module does not reference Design.
