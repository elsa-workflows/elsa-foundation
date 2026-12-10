# Tasks: Dispatch a workflow chosen by an expression

Spec: [spec.md](spec.md) · Plan: [plan.md](plan.md)

## Phase 1: the activity, publication and the warning

- [x] T001 Add `DispatchTargetResolver` (one eligibility rule) in `DispatchWorkflow/Runtime/Services` (FR-004)
- [x] T002 `DispatchPinSource`: literal path through the resolver (candidates per T006b); computed target gets the
      marker and no pin or dependency (FR-001, FR-002, FR-010)
- [x] T003 `DispatchWorkflow`: resolve a computed target when the step runs; fault `dispatch.target-not-eligible`
      with its reason (FR-004 to FR-009)
- [x] T004 Secret refusal reason on `WorkflowDefinitionId` becomes `PersistedByActivity` (FR-012)
- [x] T005 `DispatchComputedTargetValidator` with warning `DispatchWorkflow/ComputedTarget`; input description as the
      field note (FR-017)
- [x] T006a Start authority `CommittedDispatch`: `WorkflowExecutionStartDispatch`, `WorkflowStartDispatcher`,
      `ChildStartExecutor`, the record marker `runtime.dispatch.targetResolvedAtRunTime`; ADR 0043 and ADR 0040
      amendment text, proposed (FR-007)
- [x] T006 Tests: publication, run time, republish, not-eligible reasons, awaited form, replaced source before child
      start, validator (US1, US2, US3, US5)

## Phase 2: conversion of Execute Workflow and Dispatch Workflow

- [x] T007 New value contract for the target; remove the refusal; `ComputedTargetGuidance` becomes the warning's
      guidance (FR-018)
- [x] T008 Warning `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`, code-table entry (FR-019)
- [x] T009 Report: definitions with a computed target under Take into account (FR-020)
- [x] T010 Tests: conversion, publish of the converted definition, report carries no expression text (US4)

## Phase 3: conversion of Bulk Dispatch Workflows

- [x] T011 `Elsa3BulkDispatchChildRewrite`: computed target carried; inputs built from the item alone (FR-021)
- [x] T012 Warning `ELS3-BEHAVIOUR-BULK-DISPATCH-TARGET-COMPUTED`, code-table entry (FR-021)
- [x] T013 Tests: conversion, the unfiltered inputs script, literal bulk conversion unchanged (SC-009)

## Phase 4: BPMN, documentation, fixture

- [x] T014 BPMN export writes `elsa:workflowDefinitionId` only for a literal target; test (FR-015)
- [x] T015 Activity README, `EXTENSION_POINTS.md`, converter mapping README (FR-023)
- [x] T016 Restore the original target script in the adjusted spec 1245 acceptance fixture (FR-023); the JTest
      suite run that proves SC-010 is the acceptance run's, not this pull request's. The same holds for the run-time
      half of SC-009 (a converted bulk dispatch with a computed target run against published children): this pull
      request tests the conversion, the generated `Inputs` script and the `Dispatch` node's own run-time checks.
      Publication of a converted definition is tested for Dispatch Workflow; for the bulk form it is the acceptance
      run's as well.
      The marker of FR-010 is node metadata, which the executable inspection shows for every node
- [x] T006b One tenant rule and a by-definition read: `DefinitionId` on `WorkflowExecutableSourceReferencePageQuery`,
      `ListAllByDefinitionAsync`, the in-memory and EF stores, `DispatchTargetResolver.ListCandidatesAsync` used by
      `DispatchPinSource` and the activity; tests for both stores, a literal published without a tenant, the
      ambiguous case, and a redrive after the workflow was published again (FR-004, FR-007)
- [x] T017 `python tools/ci/local_tests.py`; regenerate golden files and read the diff. The tool selects every test
      project for this change and its build stops in this worktree on three projects whose output paths are too long
      for Windows, so the seven test projects the change reaches were run with `dotnet test` instead
- [x] T018 Review rounds until clean; set the spec's status to `Implemented`
