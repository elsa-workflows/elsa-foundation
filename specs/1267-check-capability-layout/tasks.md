# Tasks: Validate capability layout and project dependencies

[Plan](plan.md) · [Acceptance](spec.md) · Provisional. Begin only after approval and integration of the applicable decisions and specification.

## Phase 1: Setup

- [ ] T001 Inventory the existing positive and negative cases in `tools/ci/test_module_layout.py` and map the checks in `tests/Architecture/Tests/ArchitectureGuardTests.CoreImplementationShape.cs` to their replacements.

## Phase 2: Foundations

- [ ] T002 Define the project, subject and move identities from [the contract](contracts/verification.md) in `tools/ci/module_layout.py`. Separate finding production from filtering.

## Phase 3: User Story 1 - Find related behavior

- [ ] T003 [US1] Add table-driven flat, nested operation, local group, root technical bucket and nearest-project cases in `tools/ci/test_module_layout.py` (FR-001–002).
- [ ] T004 [US1] Implement project-relative folder and namespace classification in `tools/ci/module_layout.py`. Test Turns and actor Ownership as valid concerns. Report Graph root Models and Contracts in the full inventory and newly introduced equivalents in change mode.

**Independent check** Compare the same operation in a flat folder, a local group and a project-wide technical folder. All accepted placements pass and each deliberately forbidden placement identifies the correct project and path.

## Phase 4: User Story 2 - Isolate each regression

- [ ] T005 [US2] Exercise unchanged debt, fresh files, modified violations, namespace-only changes, cross-project moves, splits, copies and deletions in `tools/ci/test_module_layout.py` (FR-003, FR-006).
- [ ] T006 [US2] Replace whole-module skipping in `tools/ci/module_layout.py` with individual findings in change and full modes. Test unreadable input and reproducible ordering.

**Independent check** Seed a pre-existing root group and add a separate namespace mismatch. Repeat on a move and a deletion. All seeded new violations remain visible with or without a historical violation in the same module. Only the full review lists the unchanged one.

## Phase 5: User Story 3 - Check who may call an operation

- [ ] T007 [US3] Prove allowed supported calls, private access, aliases, qualified endpoint calls and standalone generic operation names in `tests/Architecture/Analyzers/Tests/CapabilityBoundaryTests.cs` (FR-004–005).
- [ ] T008 [US3] Implement the semantic checks in `tools/Analyzers/CapabilityBoundaryAnalyzer.cs` and register diagnostics in `tools/Analyzers/AnalyzerReleases.Unshipped.md`.
- [ ] T009 [US3] Replace blanket implementation-shape restrictions in `tests/Architecture/Tests/ArchitectureGuardTests.CoreImplementationShape.cs` with fixtures for ordinary defaults, provider violations and protected interfaces. Align the interface check in `tools/ci/module_layout.py`. Require evidence for each exemption.

**Independent check** Compare a call to a public contract with direct endpoint and private implementation calls, including a fully qualified reference. Each pair of supported and private calls yields different outcomes for the right reason, with the same result after a change of spelling.

## Phase 6: Integration and handoff

- [ ] T010 Run the [walkthrough](quickstart.md) and `tests/Architecture/Boundaries/Tests/FolderBoundaryTests.cs`. Compare the old and new results and account for each difference before replacing a guard.
- [ ] T011 Document invocation and ownership in `docs/contributing/backend-conventions.md`. Hand the full findings contract to the inventory checks.
- [ ] T012 Move lasting guidance to the owning documentation and delete `specs/1267-check-capability-layout/` in the final implementation PR under the [transition rule](../../docs/reference/spec-lifecycle.md#transition-rule).

## Dependencies & Execution Order

Establish the fixture and inputs first. Deliver story 1 as the first independently verifiable increment. Then complete stories 2 and 3. Keep a single writer for each shared check. While one contributor verifies folder cases, another may prepare isolated semantic examples. Merge shared comparison logic before testing old and new findings together.

## Implementation Strategy

Test each change against its negative control and retain the prior checks until replacement coverage is demonstrated. Run the affected tests at the integrated revision. Report skipped checks separately.
