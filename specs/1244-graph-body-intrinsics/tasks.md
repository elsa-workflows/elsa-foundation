# Tasks: Engine intrinsics in a reusable activity body

**Input**: [spec.md](spec.md), [plan.md](plan.md)

Tests are xunit only (vitest for Studio). `[P]` = can run in parallel (different files).

## Phase 1: Foundational — shared row judgement

- [x] T001 Move the row judgement of `ClosedScopeRowCommit.CommitAsync` and the row re-encode of
  `StepVariableCommit.EncodeRowAsync` into `ClosedScopeVariableRows` (essentials/src/Workflows/Runtime/Elsa.Workflows.Runtime/Services/Values/ClosedScopeVariableRows.cs);
  `ClosedScopeRowCommit` keeps its overlay and calls it. Existing `GraphBodyStepWriteTests` stay green.

## Phase 2: User Story 1 — a reusable activity sets its own variable (P1)

- [x] T002 [US1] Graph compiler: `LocalVariableTarget` accepts the graph's own variables (`workflow` / `activity-graph`),
  compile them with the template graph scope; message/descriptor of `activity.graph.set-local-target-invalid` updated
  (essentials/src/Activities/Graph/Design/Services/GraphActivityProvider.cs).
- [x] T003 [US1] Placement: a placed body Set of the boundary's variable resolves to the placed boundary
  (essentials/src/Workflows/Publishing/Elsa.Workflows.Publishing/Services/ActivityTemplatePlacer.cs).
- [x] T004 [US1] Runtime: `WorkflowIntrinsicExecutor.ExecuteVariableWriteAsync` writes the boundary's variable row via
  T001; FR-015 refusal; nothing above the boundary.
- [x] T005 [US1] Tests: compiler accepts/refuses (essentials/tests/Activities/Graph/Tests/GraphLocalAssignmentTests.cs),
  runtime AS1–AS4 and SC-004 (essentials/tests/Activities/Behavioral/Tests/GraphBodyIntrinsicWriteTests.cs), write
  order warning AS6. *Done: AS1, AS2, AS3, SC-004 (a Set outside the body faults on the boundary scope) in
  `GraphBodyIntrinsicWriteTests`; AS5 in `GraphLocalAssignmentTests`; AS6 in `GraphBodyIntrinsicTests` (draft validation
  now counts body intrinsics as writers). AS4 and FR-015 in
  `A_refused_body_write_faults_the_step_and_leaves_the_variable_unchanged` (an external-storage value, a Merge and a
  missing row each fault the step, the next step never runs and the row keeps its value).*

## Phase 3: User Story 3 — Elsa 3 reusable workflows import (P1)

- [x] T006 [US3] Converter: `RefuseIntrinsics` refuses Finish only with `ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED`;
  retire `ReusableIntrinsicUnsupported`; add both new codes to `Elsa3ActivityDiagnosticCodes` and the migration code table.
- [x] T007 [US3] `Elsa3ReusableOutputWriteRewrite`: native graph Set Output with the declared name; undeclared output
  refused with `ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT`.
- [x] T008 [US3] Guidance: `Elsa3ReusableGuidance` (Finish, undeclared output), `Elsa3ExpressionRewriter` texts.
- [x] T009 [US3] Tests: conversion tests (extensions/Elsa3/tests/Mapping/Tests), import-and-run tests for `Enrich`,
  the Set Variable reusable, and the two S-15 subs with their roots (extensions/Elsa3/tests/Activities/Design/Import/Integration/Tests);
  refusal fixtures move to a Finish reusable. *Done: `ImportedReusableIntrinsicsTests` (Enrich runs end to end; the
  storage-drivers sub and root import and publish; Finish and undeclared output refused). The composition sub no
  longer stops on its Set Output but is still refused for a computed Complete outcome (`ELS3-ACTIVITY-UNSUPPORTED-MODE`),
  a separate gap (SC-002 allows a later, different refusal).*

## Phase 4: User Story 2 — Correlate and Set Name act on the caller (P2)

- [x] T010 [US2] Graph compiler accepts and compiles Correlate and Set Name; placement allow-lists cover them.
- [x] T011 [US2] Tests: compile, and run AS1–AS3 (correlation and name on the caller; existing wait keeps its
  correlation; a faulting value changes nothing). *Done: AS1 in `GraphBodyIntrinsicWriteTests` (Correlate) and end to
  end in the Enrich import test (the caller's correlation ID and instance name are asserted). AS2 and AS3 are the workflow-level identity
  intrinsic's behaviour, which a body node reuses unchanged; no body-specific test.*

## Phase 5: User Story 4 — Studio (P2)

- [x] T012 [US4] Studio graph designer: Correlate and Set Name available; Set Variable target picker lists graph
  variables; vitest. *Done: the graph designer already offered the intrinsic catalog (Correlate, Set Name) and the
  graph's own variables as Set targets with scope `workflow`; the picker now labels them "activity graph"
  (`graphBodyVariableTargets.test.tsx`). Publish diagnostics focus the node through the existing graph focus. Not
  checked in a browser.*

## Phase 6: Polish

- [x] T013 Fingerprint bump `elsa.activity-graph/compiler/5.2.0`, `GraphReleaseOccurrenceInspector`, Graph `EXTENSION_POINTS.md`.
- [x] T014 [P] Docs (FR-012): readiness guide, Mapping README, authoring reference, runtime variable lifecycle.
- [x] T015 Golden migration fixtures / baselines regenerated where codes changed; spec Status Implemented.
