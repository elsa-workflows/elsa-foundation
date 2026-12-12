# Tasks: Complete and finish take their outcome from an expression

**Input**: [spec.md](spec.md), [plan.md](plan.md)

## Phase 1: Graph Complete (US1, US2, US5)

- [X] T001 `Complete.computedOutcome` input; shape check faults the Complete (D-1, D-3)
- [X] T002 Boundary matches by key then name; computed fault message names the Complete, value and declared outcomes (D-4)
- [X] T003 Publish: conflict, literal refusal, reaches every emitted outcome, complete routes (D-2)
- [X] T004 Regenerate the activity contract surface baseline
- [X] T005 Behaviour tests: accepted values, key-before-name, undeclared names fault the boundary, non-outcomes fault the Complete, conflict
- [X] T006 Publish tests: computed accepted with every route, literal refused, conflict

## Phase 2: Converter (US3)

- [X] T007 Carry a JavaScript `Outcomes` to `computedOutcome`; declare exactly the declared outcomes plus `Done` (D-5)
- [X] T008 Mapping tests (shape, declared outcomes incl. one no literal names, `done` collision, refused scripts, Liquid)
- [X] T009 End-to-end run tests: routes, null and `Done`, real faults (workflow Faulted, no poisoned work item)
- [X] T010 With spec 1244 merged: flip #6272's `The_S15_workflow_as_activity_sub_no_longer_stops_on_its_Set_Output` to a publish test *(done in #6272: `The_S15_workflow_as_activity_definitions_publish` imports the sub and its root and publishes the root)*

## Phase 3: finish and plain workflows (US4)

- [X] T011 D-6 option (a): compiler accepts the expression, executor reads it; mapping and end-to-end run tests (name, one-element list, null, absent; two-name list, [], [1], "", a number, an object)

## Phase 4: Studio, native, docs

- [X] T012 Live Studio check (Migration host + Essentials Studio): the generic editor shows "Computed outcome" with its description, switches to JavaScript, keeps `'done'` after a reload, and the activity publishes 1.0.0; no Studio change needed (FR-007)
- [X] T013 Native kernel follow-up #6279: the kernel Complete takes a computed outcome (MappingRefusalTests, Native.Run GraphChecks). Follow-up #6798: the kernel `finish` takes one too (ComputedFinishTests)
- [X] T014 Docs (FR-011)
- [X] T015 Affected suites green; review loop converged in round 3; Status: Implemented
