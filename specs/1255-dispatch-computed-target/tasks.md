# Tasks: Dispatch a workflow chosen by an expression

Spec: [spec.md](spec.md) · Plan: [plan.md](plan.md)

## Phase 1: the activity, publication and the warning

- [x] T001 Add `DispatchTargetResolver` (one eligibility rule) in `DispatchWorkflow/Runtime/Services` (FR-004)
- [x] T002 `DispatchPinSource`: literal path through the resolver with unchanged output; computed target gets the
      marker and no pin or dependency (FR-001, FR-002, FR-010)
- [x] T003 `DispatchWorkflow`: resolve a computed target when the step runs; fault `dispatch.target-not-eligible`
      with its reason (FR-004 to FR-009)
- [x] T004 Secret refusal reason on `WorkflowDefinitionId` becomes `PersistedByActivity` (FR-012)
- [x] T005 `DispatchComputedTargetValidator` with warning `DispatchWorkflow/ComputedTarget`; input description as the
      field note (FR-017)
- [x] T006 Tests: publication, run time, republish, not-eligible reasons, awaited form, replaced source before child
      start, validator (US1, US2, US3, US5)

## Phase 2: conversion of Execute Workflow and Dispatch Workflow

- [ ] T007 New value contract for the target; remove the refusal and `ComputedTargetGuidance` (FR-018)
- [ ] T008 Warning `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`, code-table entry (FR-019)
- [ ] T009 Report: definitions with a computed target under Take into account (FR-020)
- [ ] T010 Tests: conversion, publish of the converted definition, report carries no expression text (US4)

## Phase 3: conversion of Bulk Dispatch Workflows

- [ ] T011 `Elsa3BulkDispatchChildRewrite`: computed target carried; inputs built from the item alone (FR-021)
- [ ] T012 Warning `ELS3-BEHAVIOUR-BULK-DISPATCH-TARGET-COMPUTED`, code-table entry (FR-021)
- [ ] T013 Tests: conversion, the unfiltered inputs script, literal bulk conversion unchanged (SC-009)

## Phase 4: BPMN, documentation, fixture

- [ ] T014 BPMN export writes `elsa:workflowDefinitionId` only for a literal target; test (FR-015)
- [ ] T015 Activity README, `EXTENSION_POINTS.md`, converter mapping README (FR-023)
- [ ] T016 Restore the original spec 1245 acceptance fixture (FR-023, SC-010)
- [ ] T017 `python tools/ci/local_tests.py`; regenerate golden files and read the diff
- [ ] T018 Review rounds until clean; set the spec's status to `Implemented`
