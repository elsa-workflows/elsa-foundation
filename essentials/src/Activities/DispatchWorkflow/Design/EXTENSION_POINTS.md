# Extension points — DispatchWorkflow design

## `DispatchWorkflowDesignFeature`

The `ActivitiesDispatchWorkflowDesign` shell feature contributes these design-time services:

- `WorkflowDefinitionOptionsProvider` under `DispatchWorkflow.WorkflowDefinitions`. It exposes only tenant-visible definitions that resolve to exactly one live Published source reference.
- `DispatchPinSource` through Publishing's generic `IExecutableCompilationSource` fan-in seam, registered by `DispatchWorkflowDesignFeature`. Publishing invokes the source during compilation, stamps its ownership, and writes the exact executable identity plus authoritative source provenance into compiled node metadata, together with the exact child artifact dependency edge.

- `BulkDispatchWorkflowsStructureHandler` through Workflows Design's `IActivityStructureHandler` contract (spec 1242). It projects, replaces, compiles and remaps the `Dispatch`, `ChildCompleted` and `ChildFaulted` slots, declares `currentItem` and `currentIndex` through `ProjectIterationVariables`, relates every child pair as `Unordered`, and answers `AssessChildResult` so a result binding between two different children is refused while bindings inside one slot keep their rules.
- `DispatchComputedTargetValidator` through Design Validations' `IDraftValidator` contributor seam (spec 1255). It reports the warning `DispatchWorkflow/ComputedTarget` at the `WorkflowDefinitionId` input of every `DispatchWorkflow` node whose target is an expression. `DispatchPinSource` contributes the node metadata `Elsa.DispatchWorkflow.ComputedTarget` for such a node, and no pin or dependency. The two kinds of target and their version rule: a literal target is pinned when the parent is published and keeps that version until the parent is published again; an expression target starts the version published when the step runs.
- `BulkDispatchSlotValidator` through Design Validations' `IDraftValidator` contributor seam, which feeds the `DraftValidating` event through its single aggregating handler `ExecuteValidations`. It reports `BulkDispatch/DispatchSlot` when a bulk node's `Dispatch` slot is empty or holds anything other than one `DispatchWorkflow`.

The design assembly references the DispatchWorkflow runtime contract assembly. The runtime assembly does not reference Design.

See the [module README](README.md#cross-domain-contributions) for the cross-domain ownership rule and the [Publishing extension catalog](../../../Workflows/Publishing/Elsa.Workflows.Publishing/EXTENSION_POINTS.md#executable-compilation-fan-in) for the host-side contract.
