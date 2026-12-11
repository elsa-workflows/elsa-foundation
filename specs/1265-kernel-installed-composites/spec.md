# Feature Specification: Installed activities with child activities on the kernel host

**Feature Branch**: `agent/claude/1265-kernel-installed-composites`

**Created**: 2026-12-11

**Status**: Implemented

**Input**: #6396 (installed .NET activities on the kernel host), the child-activities part. It is the acceptance line of
ADR 0101 slice 4 (#6780) for activities a host or module installs: "a third-party composite registers and runs with
tests". The rest of slice 4 (Sequence, If, Switch, For, ForEach, While, Do and Parallel as one class each, `StartChildren`,
`PrepareRetry`, the conformance kit for the eight, #6726, #6727) is not in this spec. Credential inputs and background
placement are spec 1263; waiting activities are slice 6.

**Not on the bridge.** ADR 0101 rejects extending the installed-activity bridge to composites (alternative 3: the
kernel calling the host for every callback through a second contract). This spec does not do that. The engine runs the
public contract class itself: `Elsa.Activities.CompositeActivity`, registered with `services.AddActivity<T>()`, created
from the registration in the service scope of the callback, with the public `Elsa.Activities.CompositeContext`. One
internal adapter node in the engine forwards Native's composite callbacks to it, so no Native twin and no per-activity
mapper rule is added. Slice 4 replaces the adapter when the engine calls `CompositeActivity` directly; the behaviour and
the tests carry over.

## Problem

A module ships "Try in order", an activity with child activities: it runs the activities in its `Attempts` slot one
after another and completes with the first that finishes on `Done`, or on `Exhausted` when none did. An author places it
in a workflow with three HTTP calls under it and publishes. On the default (kernel) host:

| What the module or author does | What happens today |
|---|---|
| Writes the class on the old runtime core with `[ActivityStructure]` / `[ActivityChildSlot]` and registers it | refused at publication and hidden in the toolbox: "Try in order takes child activities (a structure input), which this host does not run for installed activities yet" |
| Writes it on the public contract (`Elsa.Activities.CompositeActivity`) and registers it with `AddActivity<TryInOrder>()` | refused: "This host does not run the implementation registered for Acme.TryInOrder 1.0.0 yet" |

So no module or host can ship an activity with children: only the kernel's own package can. The best-practices guide
marks "Installed activities with child activities" as not yet run by the default host (`protect-an-entity.md`,
`fail-and-reject.md`), and the findings list keeps "takes child activities" as a gap.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Run an installed composite (Priority: P1)

A module registers a class derived from `Elsa.Activities.CompositeActivity` with `AddActivity<T>()`. It declares its
child slots (`[ActivityChildSlot]`) and, where it has one, its compiled structure (`[ActivityStructure]`). An author
places it with children in its slots and publishes. When a run reaches it, the composite schedules its children, hears
how each ended, and completes with an outcome and result of its choice.

**Why this priority**: it is the capability the guide pages rest on.

**Independent Test**: map and run a workflow whose root is a registered third-party composite with two children in a
slot; the children run in the order the composite schedules them; the composite completes on its own outcome.

**Acceptance Scenarios**:

1. **Given** a registered composite with children in its slot, **When** a run reaches it, **Then** the composite's
   `Execute` runs and the children it schedules run.
2. **Given** a child completes, **When** the composite hears it in `OnChildCompleted`, **Then** it sees the child's id,
   outcome, result and the tag it scheduled it with, and may schedule more or complete.
3. **Given** the composite keeps state with `SetState`, **When** a later callback runs, **Then** it reads that state
   with `GetState`, on a new object of its class (state survives only through the committed state).
4. **Given** the composite completes on an outcome it declares, with a result, **When** its parent goes on, **Then** the
   parent and later steps see that outcome and read that result.
5. **Given** the composite has inputs, **When** a callback runs, **Then** its input properties are set from their
   bindings, evaluated for that callback; `Input(key)` evaluates one input on demand.
6. **Given** the composite runs a child more than once and answers `IterationOf`, **When** the child runs, **Then** each
   activation gets its own iteration path and effect key.
7. **Given** a composite that reads its compiled structure with `Structure<T>()`, **When** it runs, **Then** it reads the
   structure publication compiled for the node.

### User Story 2 - Faults and cancellation (Priority: P1)

**Acceptance Scenarios**:

1. **Given** a child faults, **When** the composite does not override `OnChildFaulted`, **Then** the composite faults with
   the child's fault and the run faults (under the Fault incident strategy).
2. **Given** a child faults and the composite overrides `OnChildFaulted`, **When** it schedules another child instead,
   **Then** that child runs; under the Fault incident strategy the run still ends on the child's incident once the work
   left is done, as for any composite; under ContinueWithIncidents the composite hears the child through
   `OnChildCompleted` with outcome `Faulted` and the run goes on.
3. **Given** a callback throws while the composite still runs, **When** the engine runs it, **Then** the composite faults
   with the exception's type and message and the run faults; nothing of the callback's half-done scheduling survives. A
   throw after the callback completed or faulted the composite changes nothing: it has already ended.
4. **Given** the composite calls `Fault`, **Then** its running and scheduled children are cancelled and it faults, under
   either incident strategy.
5. **Given** the run is cancelled while a child of the composite waits, **When** the cancellation is applied, **Then** the
   child and the composite are cancelled and the run ends cancelled.
6. **Given** the composite calls `Cancel` on a running child and completes, **Then** the child is cancelled and the run
   goes on; `Complete` cancels any children still running.
7. **Given** a callback that neither completes, faults nor leaves a child running or scheduled, **Then** the composite
   faults with a stable code, so a run never hangs on it.

### User Story 3 - What stays refused (Priority: P2)

**Acceptance Scenarios**:

1. **Given** a node with a child in a slot the registration does not declare, **When** it is mapped, **Then** it is
   refused, naming the node and the slot.
2. **Given** a node whose compiled structure has another kind or schema version than the registration declares,
   **Then** it is refused.
3. **Given** a composite with a credential or connection input, or placed in the background, **Then** it is refused: a
   composite decides over its children and calls nothing outside.
4. **Given** a class on the old runtime core with child activities, **Then** it stays refused, and the refusal says to
   derive from `Elsa.Activities.CompositeActivity` and register it with `AddActivity`.
5. **Given** a registered leaf or waiting activity on the public contract, **Then** it stays refused as today (slices 3
   and 6).

### Edge Cases

- A composite completes on an outcome it does not declare: the composite faults with `hosted.outcome-undeclared`.
- A composite schedules a node that is not one of its own children: it faults with `hosted.composite-child-unknown`.
- A composite raises its `StateVersion`: state written by an earlier version is passed through `MigrateState` before the
  next callback; a version it cannot read faults the composite with the contract's `activity.state.version.unsupported`.
- `Record` is not kept by this host for installed composites yet: it faults the composite with
  `hosted.composite-record-unsupported` (slice 5 gives it a place in the run's history).
- A running instance is not moved to another workflow version across a live installed composite (the engine refuses
  the move, as for any composite it has no rule for).
- A trigger placed under an installed composite is not a place where a run can begin (`StartChildren` is slice 4).

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The kernel host MUST map and run a node whose registration (resolved through the activity registry) is a
  composite on the public contract, with its children in its slots. The "does not run the implementation registered"
  refusal and the registry's unavailability are removed for composites; leaves and waiting activities keep them.
- **FR-002**: The engine MUST create the composite from its registration in a service scope of its own for each
  callback, set its input properties from the node's bindings evaluated for that callback, and call `Execute`,
  `OnChildCompleted`, `OnChildFaulted` and `IterationOf` with a `CompositeContext` that offers: the node id, the child
  ids of a slot, the compiled structure, one input on demand, committed state, scheduling a child with a tag and
  variables, the running activations, cancelling one, completing with an outcome and result, faulting, and the pending
  start trigger.
- **FR-003**: State MUST be committed with the turn as JSON with the class's state version, and migrated through
  `MigrateState` when the version differs.
- **FR-004**: A child's fault MUST reach `OnChildFaulted`; an exception from a callback, an undeclared outcome, an
  unknown child and a stalled callback MUST fault the composite with a stable code; the host's own messages carry no
  input value (an exception's message is the class's own).
- **FR-005**: The mapper MUST keep refusing a child slot the registration does not declare and a compiled structure of
  another kind or schema version, and MUST refuse credential and connection inputs and background placement on a
  composite.
- **FR-006**: An old-runtime-core class with child activities MUST stay refused, with a message that names the contract
  way to write it.
- **FR-007**: The composite's compiled structure MUST be part of the node's recovery material.

### Key Entities

- **Installed composite**: a registered class derived from `Elsa.Activities.CompositeActivity`.
- **Child slot**: a named place for child activities that the class declares and the node fills.
- **Compiled structure**: the opaque payload publication compiles for the node, which the composite reads.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A third-party composite with a child slot runs its children and completes, in a unit test that maps and
  runs it.
- **SC-002**: A child fault and a thrown callback fault the run; a cancelled run cancels the composite and its waiting
  child (unit tests).
- **SC-003**: An unknown slot and a mismatched structure are refused (unit tests).
- **SC-004**: The "takes child activities (a structure input) … for installed activities yet" refusal no longer occurs
  for a contract composite.

## Assumptions

- Publication already compiles a registry composite's node with its child slots and structure (ADR 0101 slice 2); the
  kernel tests build compiled nodes directly.
- Composite callbacks are synchronous and deterministic (ADR 0101 rule 2); the engine gives them no clock, network or
  store, and the scope's services are for construction only.
- The incident strategy at the child-fault boundary (#6727) applies as for built-in composites: under
  ContinueWithIncidents a faulted child is reported through `OnChildCompleted` with outcome `Faulted`.
