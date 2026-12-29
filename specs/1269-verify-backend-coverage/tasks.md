# Tasks: Verify the whole backend and document remaining findings

[Plan](plan.md) · [Acceptance](spec.md) · Provisional. Begin only after approval and integration of the applicable decisions and specification.

## Phase 1: Setup

- [ ] T001 Map the outputs of the two producer suites and the stored-contract check to [the evidence model](data-model.md). Record input validation cases in `tools/ci/test_backend_coverage.py`.

## Phase 2: Foundations

- [ ] T002 Implement revision selection, input validation and independent tree enumeration in `tools/ci/backend_coverage.py`. Reject ambiguous invocations.

## Phase 3: User Story 1 - Find untouched problems

- [ ] T003 [US1] Add two-revision fixtures with legacy and new violations, missing roots, test-only paths, orphan projects and generated sources in `tools/ci/test_backend_coverage.py` (FR-001–002).
- [ ] T004 [US1] Implement both review modes and stable reporting in `tools/ci/backend_coverage.py`. Compare inventory with solution membership and `tools/ci/test_tiers.py` without limiting coverage to either list.

**Independent check** Seed one old and one new violation in different projects. Run both review modes on the same revision. The seeded change lists one new problem and the full review lists both. Repeated runs with identical inputs produce the same findings in the same order.

## Phase 4: User Story 2 - Account for moves and removals

- [ ] T005 [US2] Test a move, split, removal, changed provider, grouped removals, retained tests, retired behavior and missing proof in `tools/ci/test_backend_coverage.py` (FR-003–004).
- [ ] T006 [US2] Reconcile predecessors and grouped removal evidence by behavior, list uncovered cases and exempt retained tests from individual records in `tools/ci/backend_coverage.py`. Never infer test equivalence from matching source.

**Independent check** Move one project, remove another and compare two tests with identical bodies but different inputs. Verify two removals with one record. Drop one listed case or provider risk and require failure. Keep another test without a record.

## Phase 5: User Story 3 - Judge readiness from evidence

- [ ] T007 [US3] Add stale, skipped, unavailable, failed and complete examples for required evidence in `tools/ci/test_backend_coverage.py` (FR-005–006).
- [ ] T008 [US3] Aggregate results in `tools/ci/backend_coverage.py`. Keep human decisions explicit. Report unresolved owners and separate tool completeness from release readiness.
- [ ] T009 [US3] Write a reproducible walkthrough in `docs/contributing/backend-conventions.md` and link it from `docs/contributing/review-checklist.md`. Include one affected client and Studio journey example.

**Independent check** Review a mixed inventory of fixed, justified, open, stale and unchecked findings. A contributor can follow the walkthrough from a finding to its proof and reproduce the outcome without a private inventory or a running release environment.

## Phase 6: Integration and handoff

- [ ] T010 Run [the walkthrough](quickstart.md) twice against the same revisions. Compare deterministic output and show both outcomes when one required result disappears.
- [ ] T011 Run `tools/ci/backend_coverage.py` against the integrated tree. Record unresolved production findings with the owning delivery area and preserve release controls.
- [ ] T012 Move lasting guidance to the owning documentation and delete `specs/1269-verify-backend-coverage/` in the final implementation PR under the [transition rule](../../docs/reference/spec-lifecycle.md#transition-rule).

## Dependencies & Execution Order

Establish the fixture and inputs first. Deliver story 1 as the first independently verifiable increment. Then complete stories 2 and 3. Keep a single writer for each shared check. Prepare the walkthrough with fixture output while the evidence cases are being tested. Serialize changes to the report producer and rerun both modes after integration.

## Implementation Strategy

Test each change against its negative control and retain the prior checks until replacement coverage is demonstrated. Run the affected tests at the integrated revision. Report skipped checks separately.
