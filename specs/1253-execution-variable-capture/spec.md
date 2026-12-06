# Feature Specification — Execution variable value capture

**Feature Branch**: `agent/codex/6614-execution-variable-capture-spec`

**Created**: 2026-12-06

**Status**: Draft — awaiting confirmation of the revised spec.

**Input**: The [first-slice scope for #5647](https://github.com/elsa-workflows/elsa-foundation/issues/5647#issuecomment-7358907443).

## User Scenarios & Testing

### User Story 1 — Read a selected variable's committed writes after restart (P1)

A workflow author opts in one published root variable. An authorized operator reads the original values and sees
which activity execution assigned each one.

**Independent test.** Publish a synthetic workflow with one host-approved opt-in. Assign `110`, `125`, and `120`
in one committed turn. Restart the host, read the run as an operator with the existing tenant and payload access,
and verify exactly three captured occurrences and their audit records.

1. **Given** a published version with an eligible opt-in, **when** the host restarts before a new execution,
   **then** the version still selects the same declaration.
2. **Given** three activities assign the three fixture values in one committed turn, **when** the authorized
   operator reads them after another restart, **then** the results are the three JSON numbers in order with the
   corresponding activity execution IDs, and the final assigned value is `120`.
3. **Given** a workflow version without opt-in or a declaration outside the host-approved shape,
   **when** an activity executes, **then** history exposes no captured payload for that declaration.
4. **Given** an ordinary operator without payload permission or without access to the run's tenant,
   **when** the operator uses the normal read operation, **then** no payload or out-of-scope run data is disclosed.
   A successful authorized payload read produces audit evidence for the caller and occurrence.

### User Story 2 — Inspect history after omission, expiry, or erasure (P1)

An operator can tell whether a value was JSON null or whether the payload is unavailable. The assignment remains
visible after its historical payload expires or is erased.

**Independent test.** Use synthetic assignments that produce a captured null, an over-budget occurrence, a value
that expires, and one that an authorized operator erases. Inspect the same occurrences again after restart.

1. **Given** the capture allowance is exceeded, **when** the activity assigns the value, **then** execution
   continues and the assignment record shows a budget omission with no payload.
2. **Given** active captures for two synthetic occurrences, **when** one expires and an authorized operator erases
   the other, **then** the two payloads are no longer available and the original ordered assignment metadata
   remains visible with distinct expiry and erasure statuses.
3. **Given** a captured JSON `null`, **when** the authorized operator reads it, **then** it has a captured status
   with a JSON null payload. Omitted, expired, and erased occurrences have no available payload.

### User Story 3 — Read the final workflow result with capture off (P1)

An authorized workflow consumer reads the declared final result without opting into assignment history.

**Independent test.** Execute the S-15 event-output assertion against the existing terminal-output route with
assignment capture off. Verify the completed workflow returns the expected `Result.message` as ordinary JSON
under the existing output controls.

1. **Given** a workflow declares an output with `Result.message` and assignment capture is off, **when** an
   authorized consumer reads the completed run's result, **then** the usual terminal-output route returns that
   field as ordinary JSON without reconstructing a diagnostic snapshot.

### Edge Cases

- A same-name variable in a nested scope is a different declaration. Its writes create no occurrences for the
  opted-in root variable. A supported activity result bound to the selected declaration counts as an assignment.
- A restart before execution preserves the published choice. A restart after a successful commit preserves the
  same occurrences and order. An uncommitted or retried turn exposes no phantom or duplicate assignments.
- An omitted or erased historical copy does not change the live value written by the workflow or its terminal
  result. Retention and erasure apply to historical payloads.

## Requirements

### Functional Requirements

- **FR-001** — Capture MUST default to off. The published version MUST persist an explicit opt-in for one root
  variable by declaration. Capture MUST be limited to a host-approved data shape.
- **FR-002** — The first slice MUST use `elsa.json` placement under the host's capture allowance and existing
  checkpoint cap. Publication MUST preserve the existing refusal of custom drivers. Values by reference remain deferred.
- **FR-003** — Each committed assignment to the selected declaration MUST be identifiable by run, declaration,
  responsible activity execution, and position in commit order. Failed or retried commits MUST NOT expose
  uncommitted or duplicate occurrences.
- **FR-004** — An authorized operator MUST be able to read an available payload as the original JSON after restart.
  The read MUST use existing tenant and payload-access controls and be audited without copying payload bytes
  into the audit record.
- **FR-005** — An assignment over the capture budget MUST proceed. Its history occurrence MUST explain the omission
  without exposing a partial payload as an original value.
- **FR-006** — Expiry and authorized whole-payload erasure MUST remove the historical payload and preserve the
  occurrence's metadata and position. The result MUST distinguish captured JSON null, omission, expiry, and erasure.
- **FR-007** — Authorized consumers MUST still be able to read final workflow outputs through the existing route
  with historical value capture disabled, including `Result.message` for the S-15 event-output assertion.

### Key Entities

- **Published variable declaration** — Stable root variable identity and the published version's capture choice,
  bounded by host policy.
- **Assignment occurrence** — Durable run and declaration identity, activity execution, commit position, and
  payload availability.
- **Historical payload** — The original JSON for one occurrence, with independent retention and erasure.
- **Payload-read audit record** — Evidence of the authorized read identifying the caller and occurrence.

## Success Criteria

- **SC-001** — After restart, an authorized operator can recover `110`, `125`, and `120` in order with the
  three activity execution IDs. The default-off and unselected cases return zero captured payloads.
- **SC-002** — The over-budget run completes and records the omission. After expiry and erasure, both occurrences
  retain the same metadata and order, and neither payload is available. The retained JSON null is still readable
  with a captured status.
- **SC-003** — The normal payload read succeeds for the authorized tenant operator and produces the expected audit
  evidence. The regular missing-permission and different-tenant cases return no payload.
- **SC-004** — The S-15 event-output assertion can read the expected `Result.message` as ordinary JSON with
  historical capture off.

## Assumptions and Scope

- This specification applies the agreed ADR 0100, merged into the initiative branch at
  `2b95cc6a5e6857f1da273103254091eeb40a9919`. [ADR 0100 on the initiative branch](https://github.com/elsa-workflows/elsa-foundation/blob/2b95cc6a5e6857f1da273103254091eeb40a9919/docs/adr/0100-kernel-execution-variable-value-capture.md)
- [ADR 0056](../../docs/adr/0056-execution-evidence-value-capture-is-explicit-and-lean.md) covers session-scoped QA
  evidence.
- Acceptance uses synthetic values and normal authorized application paths. The
  [kernel proof](https://github.com/elsa-workflows/elsa-foundation/pull/6264) supplies the SQLite experiment,
  with production-path acceptance still to be run.
- Activity input/output capture, the 6 MB S-15 case, masking, strip-before-capture, and host-registered drivers
  are separate work. The research proof and the S-15 provisional snapshot projection are separate references.
