# BPMN neutral graph models

The `Models/` DTOs hold the BPMN composite graph's JSON names without an interpreter or Design reference.
`BpmnActivityIdentities` holds the activity, structure, slot and input names that the activities, authoring and
interchange share. `BpmnAuthoredStructure` belongs to [Design](../Design/README.md), because it owns authored
`ActivityNode` children. Elsa 4.0 does not run BPMN
([ADR 0099](../../../../docs/adr/0099-clean-slate-execution-kernel.md), #2907).
