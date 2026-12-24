# BPMN contracts and neutral graph models

This package holds what BPMN authoring, interchange and the composite activities share, without a dependency on an interpreter, provider or API host. Elsa 4.0 authors and exchanges BPMN; running it comes after release 1 ([ADR 0099](../../../../docs/adr/0099-clean-slate-execution-kernel.md)).

## Native graph and authoring boundary

The `Models/` DTOs retain the native composite graph's JSON names without an interpreter or Design
reference. `BpmnActivityIdentities` holds the existing activity/structure/slot/input vocabulary used by
both authoring and execution. The concrete runtime forwards the moved neutral CLR types.
`BpmnAuthoredStructure` belongs to [Design](../Design/README.md), because it owns authored `ActivityNode` children.
