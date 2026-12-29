# Feature Specification: Validate capability layout and project dependencies

**Feature Branch**: `agent/codex/7679-1267-check-capability-layout`

**Created**: 2026-12-29

**Status**: Draft — provisional pending agreement and integration of the applicable decisions.

**Input**: A contributor can place an operation and its tests without copying a project-wide technical hierarchy. A reviewer can identify the exact new boundary violation even in a module that has older violations.

## User Scenarios & Testing

### User Story 1 - Find related behavior (Priority: P1)

**Why this priority**: A contributor keeps a small capability flat and adds a local Models group only when needed.

**Independent Test**: Compare the same operation in a flat folder, a local group and a project-wide technical folder.

**Acceptance Scenarios**

1. Given rotation and its tests under Management, all three flat, operation-specific and locally grouped variants pass when names agree.
2. Moving unrelated capabilities into a new root Models, Services or Endpoints group reports the offending path and suggests the owning capability.

### User Story 2 - Isolate each regression (Priority: P2)

**Why this priority**: A maintainer can fix a legacy module incrementally without allowing unrelated mistakes.

**Independent Test**: Seed a pre-existing root group and add a separate namespace mismatch. Repeat on a move and a deletion.

**Acceptance Scenarios**

1. An unchanged legacy finding stays out of the change report. A new violation alongside it is reported exactly once.
2. A rename that preserves a valid location passes. Moving into an invalid location or leaving the old namespace produces a current-path finding. Deletion produces no new finding.
3. Moving an unchanged violation to another project carries the finding to the new owner in the full inventory. A newly forbidden dependency at the destination is reported in the change. Copying a file cannot transfer the original exemption to a second copy.

### User Story 3 - Check who may call an operation (Priority: P3)

**Why this priority**: A reviewer can distinguish a supported call from reaching inside another capability.

**Independent Test**: Compare a call to a public contract with direct endpoint and private implementation calls, including a fully qualified reference.

**Acceptance Scenarios**

1. A supported contract passes even when the caller uses an alias. An endpoint call or a private cross-capability dependency fails without relying on the spelling of an import.
2. An ordinary default in its own Core passes. Unneeded interfaces and unnamed operation roles are reported. A proven authorization boundary passes. A partial declaration by itself confers no exception.

### Edge Cases

Test nested projects, explicit root namespaces, multiple types in one file, fresh files in legacy folders, moves between projects and references obscured by aliases. A path outside the module layout rule remains subject to dependency checks. Shared execution concerns such as turns and ownership may stay together in the engine, Actors and Runtime Graph. Project-wide Models and Contracts folders remain findings there. Existing examples appear in the full review. Introducing one fails the change. An ambiguous ownership decision goes to review with the affected paths.

## Requirements

### Functional Requirements

- **FR-001** Use the nearest owning project and the capability path, including tests and an optional HTTP entry point. Never require a directory for every method or rely on an endpoint to identify a capability.
- **FR-002** Distinguish a technical group spanning a project from a group inside one capability. Allow the latter. Leave the judgment about a capability’s size to review.
- **FR-003** Match findings by rule, mapped symbol and offending value across project moves and splits. An owner change alone preserves an existing finding. Re-evaluate the destination and report new or worsened violations in change mode. Expose all current findings in inventory mode.
- **FR-004** Reject cross-layer dependencies and references to other capabilities’ private code or endpoints. Allow supported services and ordinary defaults. Keep existing provider and top-level dependency restrictions.
- **FR-005** Report standalone generic operation names and unwarranted service abstractions. Accept documented extension boundaries and proven protected services. Preserve external mirrors and stable contract identities.
- **FR-006** Identify the rule, subject, path, evidence and corrective action. Surface unresolved ownership and incomplete analysis explicitly. Do not assign success to files that could not be examined.

## Success Criteria

### Measurable Outcomes

- **SC-001** All accepted placements pass and each deliberately forbidden placement identifies the correct project and path.
- **SC-002** All seeded new violations remain visible with or without a historical violation in the same module. Only the full review lists the unchanged one.
- **SC-003** Each pair of supported and private calls yields different outcomes for the right reason, with the same result after a change of spelling.

## Assumptions

D-1 and D-3, ADRs 0080, 0103 and 0106. The embedding checks own the installed dependency graph and protection declaration evidence. The full inventory consumes the same classifications.

Scope covers checks and fixtures. Renaming a real source type, changing persisted data, migrating a module or imposing capability folders on shared execution machinery is outside this proposal.
