# Feature Specification: Current variable values in a kernel run's inspection

**Feature Branch**: `agent/claude/6875-kernel-run-variables`

**Created**: 2026-12-11

**Status**: Implemented

**Input**: #6875 (split out of #6764; blocks the last part of #6792). On the workflow kernel host, a run's inspection
shows the current values of its workflow (root) variables while it runs, is suspended, or has ended. A reader with the
sensitive-inspect permission sees them; a reader without it sees them redacted, by the same rule as outputs. Studio's
Variables tab shows them on a kernel host. Out of scope: opt-in assignment history (ADR 0100, #6651) and write history
(#6826).

## Problem

A workflow declares a variable `Total`. A run faults, or is suspended waiting for an event. An operator opens the run to
see what `Total` is.

| Where the operator looks | What the default (kernel) host shows today |
|---|---|
| `GET runtime/workflows/instances/{id}` | the instance, its activities, incidents and outputs; no variables |
| Studio's run view | no Variables tab: nothing advertises a variable read |
| A suspended or faulted run's outputs | nothing: outputs exist only after completion, and they are not variables |

In Elsa 3 this was the first debugging step after a failed run. The values exist: the engine keeps them in the run's
committed state. Nothing reads them.

## Decisions this spec takes (no ADR covers them)

No ADR or spec decides current-value inspection on the kernel. ADR 0100 decides opt-in *history* and calls bounded
snapshots "suitable for routine inspection". This spec takes three positions and names them so the architects can
confirm or overturn them in review:

- **D1 - Same rule as outputs, no audit record.** A current value is shown to a reader who may inspect sensitive values,
  exactly as the kernel's workflow outputs are, with no audit record per read. ADR 0100's audited payload path stays
  for assignment *history*, which this spec does not touch.
- **D2 - A sensitive declaration stays hidden.** A variable whose declared protection policy hides its value (sensitive,
  or requires encryption) is redacted for every reader, with or without the permission. This is the rule
  `ValueProtectionPolicy.HidesValue` already states for inspection.
- **D3 - A read of committed state for ordinary runs.** The actor foundation answers a read of a run's committed state
  for ordinary (published) runs, as it already does for the user-task journal and for isolated Test Runs. The current
  value is the value at the run's last committed boundary, never an uncommitted one.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Read a run's current variables (Priority: P1)

An operator with permission to inspect sensitive values opens a kernel run and reads each workflow variable's current
value, whether the run is running, suspended or has ended (completed, faulted or cancelled).

**Why this priority**: it is the GA must-fix; without it a failed run cannot be diagnosed.

**Independent Test**: read the instance details of a suspended run and of an ended run whose variables were set; each
declared workflow variable is listed with the value it holds.

**Acceptance Scenarios**:

1. **Given** a run suspended on an event after it set `Total` to 15, **When** a reader with permission reads the run,
   **Then** `Total` is listed with the value 15.
2. **Given** a run that ended (completed or faulted) after it set `Total`, **When** a reader with permission reads it,
   **Then** `Total` is listed with its last committed value.
3. **Given** a declared variable the run never set and whose declaration has no initial value, **When** it is read,
   **Then** it is listed as `null`, never omitted: the kernel starts such a variable at `null` (or its type's default)
   and reads it so, so this is the value a step would read.
4. **Given** the run's state holds no entry for a declared variable (a state committed before the declaration took
   effect), **When** it is read, **Then** it is listed as holding no value, told apart from `null`.
5. **Given** a variable named `input` or `output` (names the engine keeps under another name), **When** it is read,
   **Then** it is listed under its declared name with its own value.

### User Story 2 - Redaction (Priority: P1)

**Acceptance Scenarios**:

1. **Given** a reader without the sensitive-inspect permission, **When** they read the run, **Then** each variable is
   listed by name and marked redacted, with no value.
2. **Given** a variable whose declaration is sensitive, **When** any reader reads the run, **Then** it is marked
   redacted (D2).

### User Story 3 - Studio's Variables tab (Priority: P1)

An operator opens a kernel run in Studio and picks the Variables tab. It lists each workflow variable with its current
value, or says why the value is not shown.

**Acceptance Scenarios**:

1. **Given** a kernel host, **When** an operator opens a run, **Then** the run details show a Variables tab.
2. **Given** the tab is open, **When** the run has variables, **Then** each is shown by name with its value, or a
   "Hidden" marker when redacted, or "No value" when it holds none.
3. **Given** a host that also advertises write history, **When** the tab is open, **Then** the current values come
   first and the write history follows, as before.
4. **Given** the host cannot read the run's state (for example an ephemeral run that kept none) and advertises no
   write history, **When** the operator opens the run, **Then** there is no Variables tab, as on a host without the read;
   a link to the tab falls back to Activity.

### Edge Cases

- The run's executable is no longer held by the store: the declarations are unknown, so the view carries no variables
  field (FR-005), as for a run whose state cannot be read.
- An isolated Test Run (Studio's designer test run) reads its variables through the same rule.
- A run whose committed state cannot be read (provider without the read, retired run, or a read that timed out or
  failed transiently): the view carries no variables field; Studio shows no Variables tab for it unless the host
  advertises write history.
- A loop's iteration variables and a reusable activity's own variables are not workflow variables and are not listed.
  An activity's Test Run runs the activity's body as its root, so it carries no variables field, as it carries
  no workflow outputs.

### Known limits (accepted at architect confirmation, #6876)

- The executable is read before the committed state. A migration in between that makes a variable's policy stricter
  shows that variable's value to a sensitive-inspect reader for that window; a looser or unchanged policy fails safe.
- Sensitivity follows the workflow's data flow (ADR 0100): a variable or output that a sensitive value reaches is redacted
  for every reader. An activity answers for its own outputs, so what it makes of a sensitive input is shown unless marked.
- The committed state is read for every reader, even one who sees every variable redacted; the values are dropped
  before the view is built.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The instance details of a kernel run MUST list every declared workflow variable with its current
  committed value, while the run is running, suspended or ended, ordered by name (case-insensitive, then ordinal).
- **FR-002**: Each listed variable MUST carry its declared key and name, and whether it holds a value, holds `null`, or
  holds none.
- **FR-003**: A reader without the sensitive-inspect permission MUST see each variable marked redacted, with no value
  (the outputs rule).
- **FR-004**: A variable whose declared protection policy hides its value, or whose value is withheld, MUST be marked
  redacted for every reader (D2).
- **FR-005**: When the run's committed state or executable cannot be read, the details MUST carry no variables list,
  rather than an empty one.
- **FR-006**: The actor foundation MUST offer an optional read of an actor's committed state under the host's bound
  scope, for ordinary and isolated runs, on the shipped SQLite and PostgreSQL providers (D3).
- **FR-007**: The kernel MUST read a run's current values as a root variable frame keyed by variable key, which the
  instance details project. The run state the runtime's other reads return is unchanged; a consumer that needs the frame
  (the Elsa 3 import tests' harness) builds it from the details.
- **FR-008**: Studio MUST show the Variables tab when the run details carry variables or the host advertises write
  history, and list current values as in User Story 3.
- **FR-009**: The three Elsa 3 import run tests skipped with `#6664:` for `RootVariableFrame` (loop pass read, loop
  value script, script reads input) MUST run and pass.

### Key Entities

- **Workflow variable view**: key, name, value (or none), presence (value, null, none), redacted flag and reason.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: For a suspended run and an ended run, an operator with permission sees every declared workflow
  variable's current value in one read of the run.
- **SC-002**: No variable value reaches a reader without the sensitive-inspect permission, or any reader for a
  sensitive declaration.
- **SC-003**: The three Elsa 3 run tests named in FR-009 pass unskipped.
- **SC-004**: Studio's Variables tab is visible on a kernel host and shows the values without another request per
  variable.

## Studio acceptance record

Per `docs/contributing/studio-ux-acceptance.md`.

- **User goal:** an operator inspecting a kernel run wants to know what its workflow variables hold now, to understand
  why it waits or how it ended, without reading the journal.
- **Task journey:** open the run, pick the Variables tab, read each variable's value. The values are on the tab when it
  opens; no further action or request per variable.
- **Reference:** the run's workflow outputs list on the Details tab, for the value rendering (`RuntimeCapturedValue`).
  A redacted variable reads "Hidden: reason" (US3 AS2), where an output shows the reason alone: the variable list
  mixes values and hidden rows, so the marker says which is which.
- **Observable states:** populated; a variable holding `null`; a variable holding no value ("No value"); a redacted
  variable (no permission, or sensitive); a workflow with no variables ("This workflow declares no variables."); a run
  whose state cannot be read (no tab, unless write history is advertised); loading (the write history's loading message
  shows only when there are no current values). Narrow layouts reuse the outputs list's styles and are not changed.
- **Coverage:** two Studio component tests: the tab lists the four value states apart, and no tab appears without
  current values or write history. The ordering with write history (US3 AS3) is the unchanged order of the tab's
  sections and has no test of its own.
- **Composed proof:** not run for this change. No composed journey covers a kernel run's Variables tab yet, and local
  whole-host runs are not used here; the PR states this as open evidence for Code Review.

## Assumptions

- Only workflow (root) variables are in scope; container, iteration and reusable-body variables are not.
- Assignment history (ADR 0100, #6651), write history and the lifecycle panel (#6826) are out of scope.
- The other `#6664:` skips that need Run JavaScript to write variables (#6792, PR #6871) stay with that work.
- No local whole-host or integration runs: the Elsa 3 import tests are proven in CI.
