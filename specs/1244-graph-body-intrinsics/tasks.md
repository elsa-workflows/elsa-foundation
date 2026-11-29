# Tasks: Engine intrinsics in a reusable activity body

**Input**: [spec.md](spec.md), [plan.md](plan.md)

Tests are xunit only (vitest for Studio). `[P]` = can run in parallel (different files).

## Phase 1: Foundational — shared row judgement

- [ ] T001 Move the row judgement of `ClosedScopeRowCommit.CommitAsync` and the row re-encode of
  `StepVariableCommit.EncodeRowAsync` into `ClosedScopeVariableRows` (essentials/src/Workflows/Runtime/Elsa.Workflows.Runtime/Services/Values/ClosedScopeVariableRows.cs);
  `ClosedScopeRowCommit` keeps its overlay and calls it. Existing `GraphBodyStepWriteTests` stay green.

## Phase 2: User Story 1 — a reusable activity sets its own variable (P1)

- [ ] T002 [US1] Graph compiler: `LocalVariableTarget` accepts the graph's own variables (`workflow` / `activity-graph`),
  compile them with the template graph scope; message/descriptor of `activity.graph.set-local-target-invalid` updated
  (essentials/src/Activities/Graph/Design/Services/GraphActivityProvider.cs).
- [ ] T003 [US1] Placement: a placed body Set of the boundary's variable resolves to the placed boundary
  (essentials/src/Workflows/Publishing/Elsa.Workflows.Publishing/Services/ActivityTemplatePlacer.cs).
- [ ] T004 [US1] Runtime: `WorkflowIntrinsicExecutor.ExecuteVariableWriteAsync` writes the boundary's variable row via
  T001; FR-015 refusal; nothing above the boundary.
- [ ] T005 [US1] Tests: compiler accepts/refuses (essentials/tests/Activities/Graph/Tests/GraphLocalAssignmentTests.cs),
  runtime AS1–AS4 and SC-004 (essentials/tests/Activities/Behavioral/Tests/GraphBodyIntrinsicWriteTests.cs), write
  order warning AS6.

## Phase 3: User Story 3 — Elsa 3 reusable workflows import (P1)

- [ ] T006 [US3] Converter: `RefuseIntrinsics` refuses Finish only with `ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED`;
  retire `ReusableIntrinsicUnsupported`; add both new codes to `Elsa3ActivityDiagnosticCodes` and the migration code table.
- [ ] T007 [US3] `Elsa3ReusableOutputWriteRewrite`: native graph Set Output with the declared name; undeclared output
  refused with `ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT`.
- [ ] T008 [US3] Guidance: `Elsa3ReusableGuidance` (Finish, undeclared output), `Elsa3ExpressionRewriter` texts.
- [ ] T009 [US3] Tests: conversion tests (extensions/Elsa3/tests/Mapping/Tests), import-and-run tests for `Enrich`,
  the Set Variable reusable, and the two S-15 subs with their roots (extensions/Elsa3/tests/Activities/Design/Import/Integration/Tests);
  refusal fixtures move to a Finish reusable.

## Phase 4: User Story 2 — Correlate and Set Name act on the caller (P2)

- [ ] T010 [US2] Graph compiler accepts and compiles Correlate and Set Name; placement allow-lists cover them.
- [ ] T011 [US2] Tests: compile, and run AS1–AS3 (correlation and name on the caller; existing wait keeps its
  correlation; a faulting value changes nothing).

## Phase 5: User Story 4 — Studio (P2)

- [ ] T012 [US4] Studio graph designer: Correlate and Set Name available; Set Variable target picker lists graph
  variables; vitest.

## Phase 6: Polish

- [ ] T013 Fingerprint bump `elsa.activity-graph/compiler/5.2.0`, `GraphReleaseOccurrenceInspector`, Graph `EXTENSION_POINTS.md`.
- [ ] T014 [P] Docs (FR-012): readiness guide, Mapping README, authoring reference, runtime variable lifecycle.
- [ ] T015 Golden migration fixtures / baselines regenerated where codes changed; spec Status Implemented.
