# Elsa.Activities.Bpmn.Composite

The `ActivitiesBpmn` feature registers the `BpmnProcess` and `BpmnDecision` activity types, so that BPMN processes can be authored, imported and exported. Elsa 4.0 does not run BPMN: a workflow that contains either activity is refused when it is published ([ADR 0099](../../../../docs/adr/0099-clean-slate-execution-kernel.md)). The [Design feature](../Design/README.md) owns the authored structure. The [Interchange module](../Interchange/README.md) owns XML import and export.
