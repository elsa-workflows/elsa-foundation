# Tasks: Run JavaScript reads and writes workflow state on the kernel host

**Spec**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md)

## Phase 1: Engine and host (User Stories 1–3, P1)

- [x] T001 Add `INativeStepState`, `NativeVariableRead`, `ActivityContext.StepState` and the `INativeScripts` overload in `Native/Activities/Authoring.cs`; pass `StepState` from the twin `RunJavaScript`.
- [x] T002 Add `Node.Script` (`ScriptAccess`) in `Native/Model/Authoring.cs`; describe it in `RecoveryMaterial.cs` and compare it in `StructuredMigration.cs`.
- [x] T003 Add `ScriptStepState` in `Native/Model`; create it in `Burst.Context`; apply it in `Complete`; drop it in `Fail`; split `Output` and `Label` into check and apply.
- [x] T004 Map `Node.Script` in `NativeExecutableMapper.MapNode` from the node's pinned plans, with read-only loop names and null contracts.
- [x] T005 Add `KernelScriptVariables` and `KernelScriptWorkflowState` and pass them from `JintNativeScripts`.
- [x] T006 Remove `ScriptUsesVariables`, `ScriptVariablesUnavailable` and `ScriptVariableUse`.

## Phase 2: Tests

- [x] T007 `ScriptWorkflowStateKernelTests`: read by literal and computed name; write, `setVariable`, a later step reads the write (SC-001); a capture wins; a fault applies nothing; a loop item is read-only; an undeclared write faults; a null write meets the null contract; `workflowState` output, correlation id, instance name; a reusable body's script writes its own variable and cannot see the caller's; the mapper lists pinned names and read-only loop names.
- [x] T008 Invert `MappingRefusalTests` script refusal test: the same scripts map on a host with all capabilities.

## Phase 3: Polish

- [x] T009 Build the touched projects; run the KernelHost unit tests filtered to the new and changed tests, then the KernelHost test project once.
- [x] T010 Set spec status, update `docs/architecture/definitions-on-the-kernel.md` "Outside this path" if it names the gap, and refresh EXTENSION_POINTS/maps if a check asks.

## Dependencies

T001 → T002 → T003 → T004/T005 → T006 → T007/T008 → T009 → T010.
