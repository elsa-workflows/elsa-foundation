# Feature Specification: Complete and finish take their outcome from an expression, checked at run time

**Feature Branch**: `agent/claude/3052-computed-complete-outcome`

**Created**: 2026-11-29

**Status**: Implemented

**Input**: Issue #6273, part of initiative #3052. The S-15 JTest corpus (PR #5662) has a reusable Elsa 3 workflow whose
Complete takes its outcome from an expression. The converter refuses it, which blocks the workflow, its caller and their
suite. Joey decided (2026-11-29) that Elsa 4 accepts an outcome expression, as Elsa 3 does, and refuses loudly at run
time when the value names no known outcome: "at publish time we cannot detect what the value is and block... but at
runtime we can refuse loudly when there is no known outcome".

## Problem

A workflow often decides its outcome from data. Joey's example: a reusable workflow calls an external API and completes
with the decision the API returns, `return getApiResponse().decision;`. There is no if/then and there are no literal
Completes, one per decision. The workflow declares the decisions it can return (`approve`, `reject`, `refer`), and its
callers route on those ports.

Elsa 3 allows this. Elsa 4 does not: the graph Complete (the activity that ends a reusable activity) and the `finish`
intrinsic (which ends a plain workflow) take only literal outcomes. So the converter refuses such a Complete with
`ELS3-ACTIVITY-UNSUPPORTED-MODE`: "The outcome is set by an expression; Elsa 4 needs literal outcomes."

The corpus case is `composition-workflow-as-activity-sub.json`. It is usable as an activity, declares `fail` and
`succeed`, and its `Complete1` sets its outcomes to `return getOutcome();`, the caller's `Outcome` input. The caller
`composition-workflow-as-activity-root.json` routes the sub's `succeed` port to a 202 response and `fail` to a 417. Both
stay blocked, and so does the suite `tests/composition/workflow-as-activity-tests.json`.

What Elsa 3 (3.6.3, `Complete.ExecuteAsync` and `InterpretOutcomes`) does at run time:

1. It evaluates `Outcomes` once, as a script whose result is a top-level `return` or the last expression's value.
2. A string is one outcome, kept exactly. A list is several outcomes: strings as they are, other items through
   `ToString()`. `null`, `undefined` and any other value (a number, a Boolean, an object) mean `Done`.
3. It completes the enclosing composite with those outcomes. The caller's flowchart follows each connection whose port
   equals one of them, compared exactly (ordinal). An outcome with no port is followed by nothing: the caller silently
   stops on that path. In a plain workflow the outcome only labels how the workflow finished.

## Options

**A. Lower the expression in the converter** to a Switch over literal Completes, one case per combination of declared
outcomes. Rejected by Joey: it gives Elsa 4 a shape the author never wrote, caps the combinations, and helps only
migrated workflows. An Elsa 4 author with the same need would still have to write the Switch.

**C. Give intrinsics a fault path, so `finish` faults like Complete.** Rejected (coordinator, 2026-11-29): intrinsics
only commit or throw, and a throw stops the run at a retryable incident. A fault outcome for intrinsics touches the
intrinsic executor, fused execution and every intrinsic kind. For `finish` it buys little, since any non-empty name is
valid there and only a malformed value (a list, a non-string, `""`) can fail, and that incident already names the node
and the value.

**B. Complete and finish take an outcome expression** (chosen). Publish cannot know the value, but it knows the set it
must come from: the reusable workflow's declared outcomes. Ports, Studio and join analysis use that set. At run time a
value outside it faults loudly. The converter carries the Elsa 3 script over.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - A reusable workflow completes with the outcome an expression returns (Priority: P1)

An author writes a reusable workflow that declares `approve`, `reject` and `refer`, and ends with one Complete whose
outcome is the expression `getApiResponse().decision`. Callers get one port per declared outcome plus `Done`, and each
run follows the port the value names.

**Why this priority**: It is the capability Joey asked for, and what the converter needs.

**Independent Test**: Publish such a reusable workflow and a caller that routes every port; run it with each value.

**Acceptance Scenarios**:

1. **Given** the expression returns `"approve"`, **When** the workflow runs, **Then** the reusable activity completes
   with `approve` and only the caller's `approve` path runs.
2. **Given** the expression returns `["approve", "refer"]` or `["refer", "approve", "refer"]`, **When** it runs,
   **Then** it completes with `approve` and `refer`, and both paths run.
3. **Given** the expression returns `null` or `undefined`, **When** it runs, **Then** it completes with `Done`.
4. **Given** the expression returns `"Done"` or `"done"`, **When** it runs, **Then** it completes with `Done`, which the
   contract emits as name `Done` with reference key `done`.
5. **Given** the reusable workflow is published, **When** a caller is designed, **Then** the activity's ports are
   exactly the declared outcomes plus `Done`: no port is added or dropped because a Complete uses an expression.

### User Story 2 - A value that names no declared outcome faults loudly (Priority: P1)

**Acceptance Scenarios**:

1. **Given** the expression returns `"escalate"` (not declared), `"Approve"` (wrong letter case) or `" approve"`,
   **When** it runs, **Then** the reusable activity faults at its boundary. The fault names the Complete, the value and
   the declared outcomes `approve`, `Done`, `refer`, `reject` (listed by reference key). No caller path after the activity runs.
2. **Given** the expression returns `["approve", "escalate"]`, **When** it runs, **Then** it faults the same way.
3. **Given** the expression returns `""`, `[]`, `["approve", 1]`, `42`, `true` or an object, **When** it runs,
   **Then** the Complete faults, naming itself and the value. (Elsa 3 completed with `Done` for a number, a Boolean or
   an object.)

### User Story 3 - The JTest composition converts and routes on the sub's outcome (Priority: P1)

An engineer migrates the original `composition-workflow-as-activity-sub.json` and `-root.json` unchanged.

**Acceptance Scenarios**:

1. **Given** the original sub, **When** it is converted, **Then** `Complete1` becomes a graph Complete whose outcome
   expression is the converted `return getOutcome();`, and the activity declares `Done`, `fail` and `succeed`.
2. **Given** the root sends outcome `succeed` or `fail`, **When** it runs, **Then** it answers 202 or 417.
3. **Given** the root sends `unknown_outcome`, **When** it runs, **Then** the sub faults, naming `unknown_outcome` and
   the declared outcomes. Elsa 3 silently stopped and answered 200 with no response; this deliberately differs (SC-002).

### User Story 4 - A plain workflow finishes with the outcome an expression returns (Priority: P2)

A workflow that is not reusable ends with `finish`, which names one outcome. Nothing routes on it, so any non-empty name
is accepted.

**Acceptance Scenarios**:

1. **Given** a root-flowchart Complete whose outcome expression returns `"Approved"`, **When** the workflow runs,
   **Then** it finishes with outcome `Approved`, whether or not the workflow declares it.
2. **Given** the expression returns `null` or `undefined`, **When** it runs, **Then** it finishes with `Done`.
3. **Given** the expression returns `["Approved"]`, **When** it runs, **Then** it finishes with `Approved`.
4. **Given** the expression returns `""`, `["Approved", "Rejected"]`, `[]`, `[1]`, a number, a Boolean or an object,
   **When** it runs, **Then** the run
   stops at an incident on the finish node whose message names it, the value, and that `finish` takes one outcome name.
5. **Given** the Complete is not in the root flowchart, **When** converted, **Then** it becomes `finish` with the same
   outcome expression, as a literal Complete at any depth does: Elsa 3 ends the whole workflow there too. (Until
   2026-12 it was refused, on the mistaken reading that a nested Complete ended only its container.)

### User Story 5 - An Elsa 4 author sets an outcome expression in Studio (Priority: P2)

**Acceptance Scenarios**:

1. **Given** a Complete in a reusable workflow's body, **When** the author binds its computed outcome to a JavaScript
   expression, **Then** the draft saves and publishes, and the literal outcome inputs stay unset.
2. **Given** a Complete with both an outcome expression and a literal outcome, **When** it is published, **Then**
   publish refuses it with the existing conflict diagnostic.

### Edge Cases

- **A declared outcome whose name and reference key differ** (Elsa 3 `Done` → key `done`; an Elsa 4 author's outcome
  with a display name). A value matches an emitted outcome by reference key first, then by name, both exactly. One
  outcome's name may equal another's reference key (an Elsa 4 author can declare that); the reference key wins.
- **Several values resolving to one outcome** (`["Done", "done"]`). The outcome is completed with once.
- **A contract that does not emit `Done`** (an Elsa 4 author's choice). `null` then faults like any value that names no
  emitted outcome. Converted workflows always emit `Done`.
- **The expression throws.** Elsa 4 handles it as it handles any input expression that throws: the run stops at a
  retryable input-failure incident.
- **Native kernel host** (Actor Foundation, the Workbench's opt-in Core Preview). Since #6279 its Complete takes one
  outcome, a literal list, or a computed outcome, with the faults above. Since #6798 its `finish` takes an outcome
  expression too, with the values of FR-006. One difference: the kernel has no retryable incident, so a value that is
  not one outcome name faults the finish node (`finish.outcome.invalid`, with FR-006's message) and the run with it,
  as any failing input does there.
- **Elsa 3 Liquid or C# outcome expressions.** They stay refused, as every non-JavaScript expression is.

## Requirements *(mandatory)*

### Functional Requirements

**Elsa 4 graph Complete**

- **FR-001**: The graph Complete MUST accept a computed outcome: one input bound to an expression whose value is
  `null`/`undefined`, an outcome name or reference key, or a list of them. It is exclusive with the literal `outcome`
  and `outcomes`: setting it together with either is the existing `activity.graph.complete.outcome-conflict`. A literal
  on the computed input is refused at publish with guidance to use `outcome`/`outcomes`, so publish stays exact for
  literals.
- **FR-002**: Publish MUST treat a Complete with a computed outcome as able to complete with any emitted outcome of the
  reusable activity's contract, in any combination. The contract's outcomes, the caller's ports, the boundary's complete
  routes and the outcome-mapping checks follow from that. The literal path is unchanged.
- **FR-003**: At run time the value MUST map to outcomes as follows: `null` or `undefined` → the natural outcome `done`;
  a string → one outcome; a list whose items are all strings → those outcomes, duplicates dropped. Each string matches
  an emitted outcome by reference key, else by name, exactly (no trimming, letter case kept).
- **FR-004**: Any other value MUST fault loudly, before the boundary completes and before any caller path runs, as an
  activity fault (the workflow faults), not as a retryable poisoned work item, since retrying cannot change the value:
  - a value that is no outcome (`""`, an empty list, a list with a non-string item, a number, a Boolean, an object)
    faults the Complete (`activity.graph.complete.computed-outcome-invalid`), naming it and the value;
  - a name that matches no emitted outcome faults the reusable activity at its boundary, the one place that knows the
    declared outcomes (`activity.graph.complete.outcome-unknown`), naming the Complete, the value, the name and every
    emitted outcome.
  The Complete is named by its display name, else its node id in the reusable workflow's body, with its executable node
  id. There is no cap on lists. Only a script that itself throws stays a retryable input-failure incident, as for any
  input expression.
- **FR-005**: Join analysis is unchanged: it already treats every activity as able to select several outcomes
  (ADR 0045 §6).

**Elsa 4 `finish`**

- **FR-006**: The `finish` intrinsic MUST accept its outcome as an expression. A non-empty string finishes the workflow
  with that outcome, and so does a one-element list of a non-empty string (an Elsa 3 outcome is a collection, so scripts
  often return `["Approved"]`); `null` or `undefined` finishes with `Done`; any other value (`""`, a list of two or more,
  an empty list, a list with a non-string item, a number, a Boolean, an object) throws a message naming the node, the
  value, and that `finish` names one outcome. The literal path is unchanged. **The difference from Complete is deliberate:** a reusable Complete gives a real activity fault (the
  workflow faults), while `finish` gives a retryable `SchedulerWorkPoisoned` incident and the workflow stays Running,
  because an intrinsic has no fault path (option C, rejected). An expression that declares `Any` is read as it is, so
  the message shows a list as a list; one that declares `String` is coerced first.

**Studio**

- **FR-007**: Studio MUST let an author bind the Complete's computed outcome to an expression. If the generic input
  editor already does, no Studio change is made; otherwise the minimal change is made, with vitest coverage. `finish`
  is authored through its existing outcome input.

**Converter**

- **FR-008**: An Elsa 3 Complete whose `Outcomes` is JavaScript MUST convert to the graph Complete with the computed
  outcome (reusable workflow, any depth), or to `finish` with an outcome expression (plain workflow, root flowchart
  only, as today). The script goes through the normal JavaScript conversion (host functions, reads, strict mode); a
  script that conversion refuses elsewhere is refused here too.
- **FR-009**: For a reusable workflow, the converted activity MUST declare exactly the workflow's declared outcomes plus
  `Done`. A computed Complete counts as reaching every declared outcome, so no declared outcome is dropped as unreached.
  The `done` collision and undeclared-outcome diagnostics apply to the declared outcomes and to literal Completes as
  today.
- **FR-009a**: A converted computed Complete of a reusable workflow MUST report the warning
  `ELS3-BEHAVIOUR-COMPUTED-OUTCOME-UNDECLARED`, naming the declared outcomes: Elsa 3 followed no connection for a value
  that names none of them, and Elsa 4 faults (FR-004). The guidance is to return a declared outcome, or to declare one
  for every other value (#6290).
- **FR-010**: An Elsa 3 outcome expression in another language stays refused with `ELS3-ACTIVITY-UNSUPPORTED-MODE` and
  guidance to use JavaScript or literal outcomes. Literal-outcome conversions MUST stay byte-identical.
- **FR-011**: The converter documentation (`extensions/Elsa3/src/Mapping/README.md`), the migration readiness reference
  and the graph Complete's activity documentation MUST describe the computed outcome.

### Key Entities

- **Computed outcome**: the graph Complete's expression-bound input whose run-time value names the outcome(s).
- **Emitted outcomes**: the reusable activity contract's public boundary outcomes, each with a reference key and a name;
  the set a computed outcome may name.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The original `composition-workflow-as-activity-sub.json` and `-root.json` convert and publish with no
  error diagnostic, once spec 1244 is merged for the sub's SetOutput.
- **SC-002**: On the Migration host, `workflow-as-activity-tests.json` passes its `succeed` and `fail` cases with the
  original definitions. Its `unknown` case (Elsa 3: 200, no response) now faults with the value and the declared
  outcomes; S-15 records it as an engine value with migration guidance, as for W2 and W5.
- **SC-003**: Run tests cover every accepted value shape in FR-003 and at least four rejected values in FR-004, for the
  graph Complete, and the accepted and rejected shapes in FR-006 for `finish`.
- **SC-004**: A publish test proves the caller's ports are exactly the declared outcomes plus `Done` for a reusable
  workflow whose only Complete is computed, including a declared outcome no literal Complete names.
- **SC-005**: Every existing Complete, `finish`, End and graph-activity test passes. The only changed ones are the two
  converter refusal tests whose JavaScript outcome example now converts; they refuse a Liquid outcome instead.

## Assumptions

- Elsa 3 behaviour is taken from elsa-core `release/3.6.3`: `Complete.ExecuteAsync`, `InterpretOutcomes`, and the
  flowchart's ordinal port match (`Flowchart.Tokens`, `ConnectionsExtensions.OutboundConnections`).
- The reusable activity's contract outcomes are authored (by the author or the converter); publish checks Complete nodes
  against them. The boundary already faults an unknown reference key at run time (`activity.graph.complete.outcome-unknown`).
- The classic runtime is in scope; the native kernel host followed (Complete: #6279, `finish`: #6798; edge case above).
- Pre-stable: no compatibility shim; affected fixtures are regenerated.
