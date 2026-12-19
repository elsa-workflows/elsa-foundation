# Feature Specification: Studio's catalog matches what the kernel runs

**Feature Branch**: `agent/claude/catalog-matches-kernel`

**Created**: 2026-12-11

**Status**: Implemented — 2026-12-11, on branch `agent/claude/catalog-matches-kernel`.

**Input**: The owner's decision of 2026-12-11 that the workflow kernel is the source of truth, and the generated activity
reference's list of places where Studio's catalog and the kernel disagree. This spec fixes four of them.

## Problem

Studio's design-time catalog is what an author sees: the outcomes an activity can end on, and the value an input has when
the author leaves it empty. Organisations build their own studios on the same catalog. When the catalog says one thing
and the kernel does another, the author builds a workflow that behaves differently from what the designer shows.

The generated reference found these disagreements:

| Activity | Catalog shows | Kernel does |
|---|---|---|
| Send HTTP Request | Outcomes Done, Failed, Timeout | Can also end on **ResponseTooLarge**, when the response body is larger than the host allows |
| Send HTTP Request | Timeout: no default | Waits 60 seconds when Timeout is not set |
| HTTP Endpoint | Start new workflows: no default | Off when not set: the endpoint only waits in a running workflow |
| HTTP Endpoint | Supported methods: no default | GET when not set |
| Switch | Outcomes Default and Break only | One outcome per case, named after the case's label; in Match any mode, every matching case's label |
| For Each | Expose index: on by default, can be turned off | Ignores it: the body can always read `currentIndex` |

Example. An author connects only Done and Failed after a Send HTTP Request that downloads a large file. The kernel ends
the activity on ResponseTooLarge, which the designer never offered, so nothing follows it and the author cannot see why.

The first five are the catalog being wrong. The last is the kernel being wrong: the setting exists in the catalog, the
old core honours it, and the kernel does not.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Send HTTP Request shows everything the kernel can do (Priority: P1)

An author placing a Send HTTP Request sees the ResponseTooLarge outcome and sees that Timeout is 60 seconds unless set.

**Why this priority**: an unconnected outcome the designer never showed is a silent dead end in a running workflow.

**Independent Test**: scan the HTTP activities and read the Send HTTP Request entry.

**Acceptance Scenarios**:

1. **Given** the catalog, **When** Send HTTP Request is read, **Then** its outcomes include ResponseTooLarge next to Done, Failed and Timeout.
2. **Given** the catalog, **When** the Timeout input is read, **Then** its default is 60 seconds.
3. **Given** a node with expected status codes, **When** its outcomes are read, **Then** ResponseTooLarge is still among them.

### User Story 2 - HTTP Endpoint shows its defaults (Priority: P1)

An author placing an HTTP Endpoint sees Start new workflows off and Supported methods GET before changing anything.

**Independent Test**: scan the HTTP activities and read the HTTP Endpoint's two inputs.

**Acceptance Scenarios**:

1. **Given** the catalog, **When** Start new workflows is read, **Then** its default is off.
2. **Given** the catalog, **When** Supported methods is read, **Then** its default is a list holding GET.
3. **Given** a node that leaves both inputs empty, **When** it runs on the kernel, **Then** it behaves as before: it only waits, and listens for GET.

### User Story 3 - Switch describes its case outcomes (Priority: P2)

A studio built on the catalog can tell, from the catalog alone, that a Switch ends on one outcome per case, named after
the case's label, and that in Match any mode it ends on every matching case's label at once.

**Independent Test**: scan the Switch and read its outcomes description.

**Acceptance Scenarios**:

1. **Given** the catalog, **When** the Switch's outcomes are read, **Then** they describe one outcome per case of its case slot, named after the case's label.
2. **Given** the catalog, **When** the same description is read, **Then** it names Match any as the mode in which every matching label is selected.
3. **Given** a reader of the outcomes description that knows only outcomes taken from an input's values, **When** it reads the Switch, **Then** it does not mistake the case slot for an input.

### User Story 4 - For Each honours Expose index on the kernel (Priority: P1)

An author turns Expose index off. On the kernel, the loop's body no longer sees `currentIndex`, as on the old core.

**Independent Test**: run a For Each with Expose index off on the kernel and read `currentIndex` from its body.

**Acceptance Scenarios**:

1. **Given** Expose index off, **When** the body reads `currentIndex`, **Then** the loop gives it no value; an outer loop's index of that name is read instead, if there is one.
2. **Given** Expose index on or not set, **When** the body reads `currentIndex`, **Then** it reads the pass's index, as today.
3. **Given** Expose index off, **When** the loop runs several passes, **Then** each pass is still a separate iteration of the loop, also when a pass is retried.

### Edge Cases

- A workflow published before this change has no Start new workflows, Supported methods or Timeout binding. The kernel
  host still fills in off, GET and 60 seconds for it.
- Expose index not set: on, as before.
- Expose index bound to an expression: the kernel reads its value when the loop starts and keeps it for every pass.
  The host checks reads only against a literal, so it treats such a loop as declaring `currentIndex`: a read of it is
  accepted and, when the expression gives false, finds no value at run time, or an enclosing For Each's `currentIndex`
  when one exposes it. Bind Expose index to a literal when the body reads the index.
- Expose index written as text ("false"): read as the publication reads it.
- A reusable activity's own variable named `currentIndex`, inside a For Each whose Expose index is the literal off: it is
  no longer hidden by the loop, so it is not refused.
- A retried pass must have the shape the loop chose when it started: with the index in its scope, or without it.
- A Send HTTP Request published from now on without a Timeout carries the declared 60 seconds, so the old core's
  configured default timeout applies only to nodes published before.
- The old core never ends Send HTTP Request on ResponseTooLarge; the catalog lists it because the kernel does.
- A collection default written in the Object syntax (Create User Task's actions) stays JSON text in the catalog, as
  the designer parses that syntax itself.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The catalog MUST list ResponseTooLarge as an outcome of Send HTTP Request.
- **FR-002**: The catalog MUST show 60 seconds as the default of Send HTTP Request's Timeout.
- **FR-003**: The catalog MUST show off as the default of HTTP Endpoint's Start new workflows.
- **FR-004**: The catalog MUST show a list holding GET as the default of HTTP Endpoint's Supported methods, as a list and not as text.
- **FR-005**: The Switch's outcomes description MUST state that the Switch ends on one outcome per case of its case slot, named after the case's label, and the mode in which it ends on every matching label.
- **FR-006**: The Switch's description MUST NOT be readable as outcomes taken from an input, by readers that only know those.
- **FR-007**: The kernel's For Each MUST NOT give its body `currentIndex` when Expose index is off; it MUST when it is on or not set.
- **FR-008**: The kernel's For Each MUST keep each pass a separate iteration, and a retry of a pass valid, whether or not the index is exposed.
- **FR-009**: The host MUST stop refusing reads that only failed because the kernel used to declare a hidden index.
- **FR-010**: Workflows published before this change MUST run as before on the kernel.

### Out of scope

- HTTP Endpoint Authorize and Policy.
- Activities the default host does not run: BPMN, Compensation, Bulk Dispatch Workflows, Microsoft 365, Slack.
- The ADR 0101 slices (#6760), which will carry the kernel further.
- The generated reference itself; it reads the new descriptions once it learns the Switch's shape.

## Success Criteria *(mandatory)*

- **SC-001**: The reference generator reports no finding for Send HTTP Request's outcomes, HTTP Endpoint's Start new
  workflows, or For Each's Expose index. Where the catalog and the kernel give one default in two spellings
  (`00:01:00` and 60 seconds; `["GET"]` and `GET`), unit tests show the values agree; the generator compares their
  text, and its Switch finding does not read the catalog yet. Those three are the generator's to settle. Checked on
  2026-12-11 with this branch merged onto the generator's branch: 50 findings went to 47.
- **SC-002**: The Switch's outcomes are described in the catalog, so a studio can show its case outcomes without knowing the Switch by name.
- **SC-003**: Unit tests cover every requirement above.

## Assumptions

- A default declared on an input is compiled as a literal for a node that leaves the input empty. Old-core nodes then
  get 60 seconds instead of the configured HTTP default timeout; the kernel is the source of truth, and its default is
  fixed at 60 seconds.
- Studio's own designer already draws the Switch's case ports from its structure; the new description is for other
  studios and tools, and Studio ignores a description kind it does not know.
