# Tasks: Verify embedded operations and protected calls

[Plan](plan.md) · [Acceptance](spec.md) · Provisional. Begin only after approval and integration of the applicable decisions and specification.

## Phase 1: Setup

- [ ] T001 Record actual Core paths and test projects from `tests/Architecture/Tests/ArchitectureGuardTests.cs`. Reconcile the four initial paths in [the plan](plan.md) with the implementation revision.

## Phase 2: Foundations

- [ ] T002 Define isolated package inputs and trusted synthetic callers under `tests/Architecture/Fixtures/EmbeddedOperations/`. Keep invalid compiler inputs out of production globs.

## Phase 3: User Story 1 - Install just the capability

- [ ] T003 [US1] Add direct, transitive, implicit, alternate-path, stale-exception and reintroduction cases to `tests/Architecture/Tests/CoreDependencyTests.cs` (FR-001–002).
- [ ] T004 [US1] Extend `tests/Architecture/Tests/ArchitectureGuardTests.cs` to inspect evaluated framework and dependency edges with an exact shrinking baseline. Coordinate this file with the layout owner.
- [ ] T005 [US1] Restore, publish and execute the isolated consumer under `tests/Architecture/Fixtures/EmbeddedOperations/Consumer/`. Check actual dependencies and pure evaluation. Retain the negative controls.

**Independent check** Install an isolated sample, run a pure evaluation and compare it with direct and indirect dependency failures. A clean consumer completes evaluation with zero forbidden dependencies. Every planted dependency has a reproducible path and no new path is accepted.

## Phase 4: User Story 2 - Protect calls and replacements

- [ ] T006 [US2] Build the bounded rotation example in `tests/Architecture/Fixtures/EmbeddedOperations/Rotation/` with a partial contract, two implementations, counted authorization and optional API adapter (FR-003–005).
- [ ] T007 [US2] Exercise missing, conflicting, anonymous and overloaded declarations via compilation fixtures in `tests/Architecture/Tests/EmbeddedOperationsDeclarationTests.cs`. Require operation-specific diagnostics. Distinguish fixture from production generator evidence.
- [ ] T008 [US2] Test both registration orders and public resolutions in `tests/Architecture/Tests/EmbeddedOperationsAuthorizationTests.cs`. Exercise both callers, tenants and implementations. Assert exact status, safe body, writes and absence of bypasses.

**Independent check** Use a synthetic rotation with a counted policy and a mutation log. Compare default and replacement through both entry points. Every forbidden call leaves the mutation count at zero, even after replacement. Every allowed rotation has exactly one mutation and the expected response.

## Phase 5: User Story 3 - Make outcomes predictable

- [ ] T009 [US3] Exercise Can with revocation, absent and opted-in Try, authentication outcomes and invocation counts in `tests/Architecture/Tests/EmbeddedOperationsOutcomeTests.cs` (FR-006–007).
- [ ] T010 [US3] Inject cancellation, stale writes, domain and store failures in `tests/Architecture/Fixtures/EmbeddedOperations/Rotation/`. Check redaction and ordinary failure semantics through both supported call paths.

**Independent check** Count authorizations and invocations on success, revocation, conflict, cancellation and store failure. A preview followed by a call checks twice. Every optional attempt checks once. None of the four non-authorization failure cases becomes a denial.

## Phase 6: Integration and handoff

- [ ] T011 Run [the isolated walkthrough](quickstart.md) and `tests/Architecture/Tests/PermissionAuthorizationBoundaryTests.cs`. Label uncovered production evidence explicitly. Coordinate dependency removals with Identity and HTTP owners.
- [ ] T012 Document the isolated example and known limits in `docs/contributing/backend-conventions.md`. Hand declaration and dependency results to layout and full verification.
- [ ] T013 Move lasting guidance to the owning documentation and delete `specs/1268-verify-embedded-operations/` in the final implementation PR under the [transition rule](../../docs/reference/spec-lifecycle.md#transition-rule).

## Dependencies & Execution Order

Establish the fixture and inputs first. Deliver story 1 as the first independently verifiable increment. Then complete stories 2 and 3. Keep a single writer for each shared check. The isolated consumer and invalid declaration inputs can be prepared independently. Operation outcomes depend on the counted fixture. Share no package cache or caller state between runs.

## Implementation Strategy

Test each change against its negative control and retain the prior checks until replacement coverage is demonstrated. Run the affected tests at the integrated revision. Report skipped checks separately.
