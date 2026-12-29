# Feature Specification: Verify the whole backend and document remaining findings

**Feature Branch**: `agent/codex/7679-1269-verify-backend-coverage`

**Created**: 2026-12-29

**Status**: Draft — provisional pending agreement and integration of the applicable decisions.

**Input**: A reviewer can distinguish a safe change from an incomplete backend review. A release coordinator can locate unresolved findings, their owners and evidence on the integrated revision without relying on counts of changed files.

## User Scenarios & Testing

### User Story 1 - Find untouched problems (Priority: P1)

**Why this priority**: A reviewer can see the effect of a change and still audit the entire backend.

**Independent Test**: Seed one old and one new violation in different projects. Run both review modes on the same revision.

**Acceptance Scenarios**

1. The change report contains only the new problem. The whole-backend report contains both and identifies exactly which files and projects were examined.
2. An empty change cannot hide untouched findings. A missing root, failed check, unavailable base or partial inventory is reported as incomplete.

### User Story 2 - Account for moves and removals (Priority: P2)

**Why this priority**: An area owner can explain why a finding disappeared and which test still protects a behavior.

**Independent Test**: Move one project, remove another and compare two tests with identical bodies but different inputs.

**Acceptance Scenarios**

1. A move maps old to new once. A missing project without evidence cannot silently reduce scope. A newly added project appears automatically.
2. One retirement record can cover all removed tests of the same behavior if it lists the tests and shows surviving coverage for each distinct risk or the explicit retirement decision. Retained tests need no individual justification. Distinct inputs, isolation or provider failure modes stay visible even when bodies match.

### User Story 3 - Judge readiness from evidence (Priority: P3)

**Why this priority**: A coordinator can distinguish an accepted design trade-off from unfinished work.

**Independent Test**: Review a mixed inventory of fixed, justified, open, stale and unchecked findings.

**Acceptance Scenarios**

1. Only a verified fix or a specific reviewed justification resolves an item. A changed subject invalidates old evidence. Missing, stale, skipped or failing required checks preclude a clean assessment.
2. The report includes affected host, client and Studio evidence where relevant. It separates initiative checks from Secrets acceptance, whole-backend completion and release authorization.

### Edge Cases

Exercise a rename with a changed namespace, a split project, excluded generated sources, a project outside the solution, zero selected tests, an empty baseline, a lost provider result and a missing stored-contract report. A directory name can never exempt the engine or Actors from the full review.

## Requirements

### Functional Requirements

- **FR-001** Enumerate tracked projects and relevant non-project sources from the reviewed revision. Cover Foundation, engine, modules, hosts, shared tests, tooling and samples. Inventory affected Studio and other consumers and explain every exclusion.
- **FR-002** Use the same rule definitions in change and full modes. Record the base and head, scope, input identity, examined paths and failures. Give deterministic ordering and distinguish a clean outcome from missing evidence.
- **FR-003** Reconcile additions, splits, moves, removals and retained exceptions against the prior inventory. Detect stale justifications and missing mappings without suppressing new findings.
- **FR-004** Account for every removed test. Group removals by behavior, listing the covered tests, distinguishing inputs, assertions, provider risks and surviving proof or retirement decision. A retained test requires no record. Duplicate source text alone is insufficient.
- **FR-005** Report findings with owner, disposition and revision-specific proof. Require explicit evidence for affected dependencies, stored contracts, execution, performance, providers, generated clients and composed Studio journeys. Record why a check is inapplicable.
- **FR-006** Publish a short contributor walkthrough showing both modes, failure recovery, correction and recheck. Keep release authority and the existing schema, public API and runtime controls unchanged.

## Success Criteria

### Measurable Outcomes

- **SC-001** The seeded change lists one new problem and the full review lists both. Repeated runs with identical inputs produce the same findings in the same order.
- **SC-002** Every tracked project and removed test is accounted for. One complete record covers multiple removals of the same behavior. Omitting a test or distinct risk prevents a clean result. A retained test requires no record.
- **SC-003** A contributor can follow the walkthrough from a finding to its proof and reproduce the outcome without a private inventory or a running release environment.

## Assumptions

D-3 and D-4, ADRs 0103 and 0106, the layout and embedding checks and their agreed outputs. Recheck the design if either producer changes. The independent stored-contract check supplies evidence to reference, not a second implementation.

The inventory is required for whole-backend sign-off. Secrets can proceed when the layout and embedding checks, headless Identity and the independent stored-contract check are integrated. Inventory work may run alongside Secrets. Completing this report is not a Secrets acceptance criterion.

Scope covers verification and guidance. The real backend rollout, production Secrets sign-off, Studio changes, final API baselines, candidate and endurance qualification stay with their respective delivery owners.
