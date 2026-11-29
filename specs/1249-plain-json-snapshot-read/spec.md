# Feature Specification: Provisional plain-JSON read of a completely captured value

**Feature Branch**: `agent/claude/3052-plain-json-snapshot-read`

**Created**: 2026-11-29

**Status**: Implemented

**Provisional**: yes. This read is replaced by the audited JSON read-back that the value-capture initiative (#5647)
designs. It adds no persisted shape, no capture policy and no new permission, so replacing it removes only the option
this spec adds.

**Input**: Initiative #3052 (Elsa 3 → Elsa 4 conversion), acceptance suite S-15 (spec 1235). The coordinator chose a
provisional read on the existing payload reads, derived from the existing diagnostic snapshot, over waiting for #5647.

## Problem

Elsa 4 captures small activity inputs and outputs, variable writes and workflow outputs completely, but only as typed
diagnostic snapshot trees. No read returns such a value as the JSON that was written.

A workflow writes the output `Result` = `{"message":"Hello from event publisher!","sent":true}`. Reading it back gives:

```json
{"kind":"object","properties":[
  {"name":"message","value":{"kind":"string","preview":"Hello from event publisher!","length":27,"truncated":false}},
  {"name":"sent","value":{"kind":"scalar","typeName":"Boolean","value":true}}]}
```

The tree holds everything needed to rebuild the value: nothing was cut. But every consumer must rebuild it themselves.
That includes the acceptance templates, an operator and an integration, and none of them can tell when a rebuild is
exact. The Elsa 3 acceptance suites that assert on values (headers, logging, basic-event, bulk-dispatch handling)
cannot be checked on Elsa 4 for this reason alone.

## What a snapshot tree keeps

A tree is **complete** when no node anywhere in it marks a loss. A complete tree keeps the value exactly:

| Value | Tree node | Kept exactly |
|---|---|---|
| number | `kind:number`, `value` | the number text as written (no rounding) |
| boolean | `kind:scalar`, `value` | yes |
| string (also dates, times, ids) | `kind:string`, `preview`, `truncated:false` | the full text |
| null | `kind:null` | yes; a member holding null stays apart from an absent member |
| object, dictionary | `kind:object`, ordered `properties` | member names and order |
| array | `kind:array`, ordered `items` | item order |

A tree is **incomplete** when any node, at any depth, is one of these:

- a `kind:truncated` node, for any of the reasons max-depth, max-total-bytes, max-properties or max-array-items;
- a `kind:string` node with `truncated:true`;
- a `kind:redacted` node (for example a member named `token` or `password`);
- a `kind:error` or `kind:unsupported` node.

A parent's own `truncated` flag does not report a truncated child, so completeness is decided over the whole tree.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Read an activity's captured input or output as plain JSON (Priority: P1)

An authorized caller (here the Elsa 4 acceptance templates) reads one activity input or output and gets the value as
plain JSON.

**Why this priority**: most of the value assertions in the acceptance suites read `activityState` and `outputs`.

**Independent Test**: run a workflow whose activity takes the input `Value` = `{"itemCount":3,"items":["a","b","c"]}`.
Read its value evidence with the plain format and compare with the input.

**Acceptance Scenarios**:

1. **Given** a completely captured input, **When** the caller reads its value evidence with the plain format, **Then**
   the response carries the value as plain JSON, equal to the value written, with the same member order and number text.
2. **Given** a captured input whose string is longer than the snapshot limit, **When** the caller reads it with the
   plain format, **Then** the read is refused with 409 and the code `snapshotIncomplete`, and the tree read still works.
3. **Given** a caller without permission to resolve payloads, **When** they read with the plain format, **Then** the
   outcome and the audit record are the same as for the tree read (denied).
4. **Given** no format, or the tree format, **When** the caller reads, **Then** the response is unchanged.

### User Story 2 - Read a variable write's value as plain JSON (Priority: P1)

An authorized caller reads one value of a variable's write history (written, overwritten or refused) as plain JSON.

**Why this priority**: the logging suite asserts on four variables of a finished instance.

**Independent Test**: a workflow sets the variable `Counter` to 42 and `Name` to "x". Read each write with the plain
format.

**Acceptance Scenarios**:

1. **Given** a completely captured write, **When** the caller reads its payload with the plain format, **Then** the
   response carries `42` (and `"x"`) as plain JSON.
2. **Given** an incomplete written snapshot, **When** read with the plain format, **Then** 409 `snapshotIncomplete`.
3. **Given** a captured JSON `null`, **When** read with the plain format, **Then** the plain value is JSON `null`.

### User Story 3 - Read a workflow instance's outputs as plain JSON (Priority: P2)

An authorized caller reads a workflow instance with the plain format and gets each output as plain JSON.

**Why this priority**: the basic-event suite asserts on `Result.message` of the final output.

**Independent Test**: the output example in Problem; read the instance with the plain format.

**Acceptance Scenarios**:

1. **Given** a completely captured output, **When** the caller reads the instance with the plain format, **Then** that
   output's value is the plain JSON.
2. **Given** an output whose tree is incomplete, **When** the caller reads with the plain format, **Then** that output
   says it is incomplete and carries no value. The other outputs and the instance are still returned.
3. **Given** a caller who may not see sensitive values, **When** they read with the plain format, **Then** the outputs
   are redacted exactly as without the format.

### Edge Cases

- A value captured in full-payload mode is already plain JSON. The plain format returns it unchanged.
- An overwritten or refused variable value is kept as written. The plain format returns it unchanged.
- An empty object or array, an empty string, zero and `false` read back as themselves.
- A value with two members of the same name keeps both (the tree keeps them in order).
- An unknown format value is refused with 400.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The value-evidence payload read MUST accept a `format` option with the values `snapshot` (the default,
  today's response) and `plain`.
- **FR-002**: The variable-write payload read MUST accept the same `format` option.
- **FR-003**: The workflow instance read MUST accept the same `format` option. It applies to the workflow outputs only.
  With `plain`, each output entry also carries its own name, so a client that walks the entries without their keys can
  still tell them apart.
- **FR-004**: With `plain`, a complete tree MUST be returned as the plain JSON value that the tree describes. Number
  text, string text, member names and order, item order and `null` are kept exactly.
- **FR-005**: With `plain`, an incomplete tree MUST be refused: 409 with the code `snapshotIncomplete` on the two payload
  reads. On the instance read, the output is marked incomplete and carries no value; the rest of the response stands.
- **FR-006**: With `plain`, a value that is not a tree (full-payload capture, overwritten or refused variable values)
  MUST be returned unchanged.
- **FR-007**: The plain format MUST NOT change who may read, the outcomes denied, not found and unavailable, or the
  audit records of the reads it is added to. A refusal for incompleteness releases no value and is audited as `unavailable`, the outcome the read already uses for a 409.
- **FR-008**: The plain format MUST NOT change what is captured or stored, nor any capture limit or policy.
- **FR-009**: The option adds no capability id. Capability ids are stable and coarse-grained (spec 220 FR-012), and this
  provisional option is described by the API's OpenAPI document instead.
- **FR-010**: The spec and the API description MUST say the format is provisional and replaced by the value-capture
  initiative's audited JSON read-back.

### Key Entities

- **Diagnostic snapshot tree**: the stored, typed description of a captured value (existing, unchanged).
- **Plain value**: the JSON value a complete tree describes.
- **Incomplete tree**: a tree with any loss marker listed under *What a snapshot tree keeps*.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: For each tree node kind, a value captured completely and read back with the plain format is equal to the
  value written, byte for byte in the default JSON baseline formatting.
- **SC-002**: Every loss marker, at the root and nested at least two levels deep, leads to `snapshotIncomplete`.
- **SC-003**: Without the format, every response of the three reads is unchanged (existing tests pass untouched).
- **SC-004**: On a fresh Migration host, the Elsa 4 acceptance templates supply `activityState`, `outputs`, variables
  and workflow output as plain values. The headers, logging and basic-event suites no longer fail on values.

## Out of scope

- Reading workflow input: Elsa 4 has no read for it. The bulk-dispatch handling-input suite stays blocked on it.
- Values larger than the snapshot limits (the big-data suite): these stay with #5647.
- Any change to capture levels, limits, storage, retention, erasure or masking.

## Assumptions

- The Elsa 4 acceptance templates live with suite S-15 and are changed there. This spec delivers the read; the template
  change is handed to S-15 as a diff.
- The JSON baseline (ADR 0091) is the formatting for the plain value.
