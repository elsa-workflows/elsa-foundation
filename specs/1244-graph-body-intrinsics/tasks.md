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
  order warning AS6. *Done: AS1 (the next body step and the output mapping read the value), AS2, and SC-004 (a Set
  outside the body, and an inner body's Set of the outer activity's variable, both fault) in
  `GraphBodyIntrinsicWriteTests`. AS3 is covered by two placed activities with separate rows, not by one placed
  activity activated twice. AS5 in `GraphLocalAssignmentTests`; AS6's draft warning in `GraphBodyIntrinsicTests` (draft
  validation now counts body intrinsics as writers); its runtime half (parallel body Sets under ADR 0092) has no
  body-specific test. AS4 and FR-015 in `A_refused_body_write_faults_the_step_and_leaves_the_variable_unchanged` (an
  encrypted value, a Merge and a missing row each fault the step with their own reason, the next step never runs and the
  row keeps its value). The external-storage half of FR-015 shares the encrypted value's check but has no test: the
  behavioural harness has no storage profile, so an external value faults earlier, in materialization. A faulting value
  expression is not tested separately.*

## Phase 3: User Story 3 — Elsa 3 reusable workflows import (P1)

- [x] T006 [US3] Converter: `RefuseIntrinsics` refuses Finish only with `ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED`;
  retire `ReusableIntrinsicUnsupported`; add both new codes to `Elsa3ActivityDiagnosticCodes` and the migration code table.
- [x] T007 [US3] `Elsa3ReusableOutputWriteRewrite`: native graph Set Output with the declared name; undeclared output
  refused with `ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT`. *Review round 2: collection import (`Elsa3ReusableActivityImportMaterializer.WithInitialOutputsAsync`, not this rewrite)
  starts a body whose root is a structure that completes with Done (not If or Switch) with one visible Set Output of null per declared output that accepts null
  (coordinator decision (a)), so an output only some paths set reads as null, as in Elsa 3
  (`An_output_no_Set_Output_wrote_reads_as_null_in_the_caller`, `A_body_Set_Output_replaces_the_initial_null`). Not
  tested: a non-nullable output left unset (stays absent), a leaf, replacement, If or Switch root (not wrapped; an If or
  Switch root that sets an output on one branch only leaves it absent on the other). The native question is
  #6280.*
- [x] T008 [US3] Guidance: `Elsa3ReusableGuidance` (Finish, undeclared output), `Elsa3ExpressionRewriter` texts.
- [x] T009 [US3] Tests: conversion tests (extensions/Elsa3/tests/Mapping/Tests), import-and-run tests for `Enrich`,
  the Set Variable reusable, and the two S-15 subs with their roots (extensions/Elsa3/tests/Activities/Design/Import/Integration/Tests);
  refusal fixtures move to a Finish reusable. *Done: `ImportedReusableIntrinsicsTests` (Enrich runs end to end; the
  storage-drivers sub and root import and publish; Finish and undeclared output refused). With spec 1248 merged,
  the composition sub (Set Output, computed Complete outcome) and its root import and publish too. US3 AS3 (a captured HTTP Endpoint projection) is
  tested at conversion only; no import-and-run test resumes an endpoint inside a reusable body.*

## Phase 4: User Story 2 — Correlate and Set Name act on the caller (P2)

- [x] T010 [US2] Graph compiler accepts and compiles Correlate and Set Name; placement allow-lists cover them.
- [x] T011 [US2] Tests: compile, and run AS1–AS3 (correlation and name on the caller; existing wait keeps its
  correlation; a faulting value changes nothing). *Done: AS1 in `GraphBodyIntrinsicWriteTests` (Correlate) and end to
  end in the Enrich import test (the caller's correlation ID and instance name are asserted on the final instance, not
  read by a later caller step). AS2 and AS3 are the workflow-level identity intrinsic's behaviour, which a body node
  reuses unchanged; no body-specific test.*

## Phase 5: User Story 4 — Studio (P2)

- [x] T012 [US4] Studio graph designer: Correlate and Set Name available; Set Variable target picker lists graph
  variables; vitest. *Done: the graph designer already offered the intrinsic catalog (Correlate, Set Name) and the
  graph's own variables as Set targets with scope `workflow`; the picker now labels them "activity graph"
  (`graphBodyVariableTargets.test.tsx`). AS2 (Correlate and Set Name offered) and AS3 (a publish diagnostic focuses
  the node) rely on the existing catalog and graph focus and have no new vitest. Not checked in a browser.*

## Phase 6: Polish

- [x] T013 Fingerprint bump `elsa.activity-graph/compiler/5.2.0`, `GraphReleaseOccurrenceInspector`, Graph `EXTENSION_POINTS.md`.
- [x] T014 [P] Docs (FR-012): readiness guide, Mapping README, authoring reference, runtime variable lifecycle.
- [x] T015 Golden migration fixtures / baselines regenerated where codes changed; spec Status Implemented.

## Phase 7: Kernel host (amendment of 2026-12-09, #6737)

- [x] T016 The kernel host advertises the `intrinsic` consumer for schema `1` beside `2`; readiness test.
- [x] T016a A kernel run read shows the correlation ID and instance name (`KernelRunStates`); test.
- [x] T017 Tests on a kernel host: the two skipped `ImportedReusableIntrinsicsTests` (the `Enrich` run, the S-15 storage-drivers publish) are no longer skipped; `SetDiscount` (a Set that reads
  its own target); a mapped run of a placed body with Set, Correlate and Set Name.
- [x] T018 Spec section "On a kernel host", Graph `EXTENSION_POINTS.md`, `docs/architecture/definitions-on-the-kernel.md`.
