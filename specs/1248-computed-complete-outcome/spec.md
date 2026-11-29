# Feature Specification: An Elsa 3 Complete whose outcome is set by an expression converts to literal Elsa 4 Completes

**Feature Branch**: `agent/claude/3052-computed-complete-outcome`

**Created**: 2026-11-29

**Status**: Draft

**Input**: Issue #6273, part of initiative #3052. The S-15 JTest corpus (PR #5662) has a reusable Elsa 3 workflow whose
Complete takes its outcome from an expression. The converter refuses it, which blocks the workflow, its caller and their
suite. The coordinator asked for this to convert, so that real migrations convert it too.

## Problem

The JTest workflow `composition-workflow-as-activity-sub.json` is usable as an activity. It declares the outcomes `fail`
and `succeed`, and its flowchart runs `SetOutput1`, then `Complete1`. `Complete1` sets its outcomes to the JavaScript
`return getOutcome();`, which reads the caller's `Outcome` input. Its caller `composition-workflow-as-activity-root.json`
sends the outcome from the HTTP request and routes the sub's `succeed` port to a 202 response and its `fail` port to a
417 response.

The converter refuses `Complete1` with `ELS3-ACTIVITY-UNSUPPORTED-MODE`: "The outcome is set by an expression; Elsa 4
needs literal outcomes." So the sub cannot be imported, the root stays blocked behind it, and the suite
`tests/composition/workflow-as-activity-tests.json` cannot run.

Elsa 4 needs literal outcomes for a good reason: publish reads them to declare the reusable activity's ports, and
Studio, port checks and join analysis rely on that list being exact. That must stay true.

What Elsa 3 (3.6.3, `Complete.ExecuteAsync` and `InterpretOutcomes`) does at run time:

1. It evaluates `Outcomes` once, as a script whose result is a top-level `return` or the last expression's value.
2. A string is one outcome, kept exactly (no trimming, letter case kept). A list is several outcomes: strings as they
   are, other items through `ToString()`. `null`, `undefined` and any other value (a number, a Boolean, an object) mean
   `Done`.
3. It completes the enclosing composite with those outcomes. The caller's flowchart follows each connection whose port
   equals one of them, compared exactly (ordinal). An outcome with no matching port is followed by nothing, and the
   caller silently stops on that path. An empty list does the same.

## Options

**A. A run-time outcome on the Elsa 4 Complete.** Let the reusable Complete take an expression. Publish could no longer
read the outcomes, so ports, Studio and join analysis would have to assume every declared outcome may fire together.
An engine and contract change for a shape only migrated workflows need. Rejected.

**B. Lower the expression to literal Completes, chosen at run time** (chosen, agreed by Joey and the coordinator). The
converter replaces the Complete with one Elsa 4 Switch in MatchFirst mode. Its value is one script that evaluates the
Elsa 3 expression once and names the case for the result. Each case holds a literal Complete:

- value `"succeed"` → Complete(`succeed`);
- value `"fail"` → Complete(`fail`);
- a list such as `["succeed", "fail"]` → Complete(`[succeed, fail]`);
- anything else → the script throws. As for any Elsa 4 input expression that throws, the run stops at the Switch with a
  retryable incident whose message names the value and the declared outcomes.

Publish sees only literal Completes, so the activity's outcomes stay exact. One Switch whose value is computed once
follows the pattern spec 1246 uses for an expression Switch mode (one node, the expression's language and conversion
unchanged), and goes one step further: a MatchFirst Switch compares one value to each case, so the expression is read
once, as Elsa 3 read it.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - The JTest composition converts and routes on the sub's outcome (Priority: P1)

An engineer migrates the original `composition-workflow-as-activity-sub.json` and `-root.json` unchanged. Both convert
and publish, and the root routes on the outcome the request names.

**Why this priority**: It is the failing corpus case, and the composition suite cannot run without it.

**Independent Test**: Convert both definitions with the S-15 run set, publish them, and run the suite.

**Acceptance Scenarios**:

1. **Given** the original sub, **When** it is converted and published, **Then** there is no error diagnostic for
   `Complete1`, and the reusable activity declares the outcomes `Done`, `fail` and `succeed`.
2. **Given** the root calls the sub with outcome `succeed`, **When** it runs, **Then** the sub completes with
   `succeed` and the root answers 202.
3. **Given** the root calls the sub with outcome `fail`, **When** it runs, **Then** the root answers 417.
4. **Given** the root calls the sub with outcome `unknown_outcome`, **When** it runs, **Then** the sub faults with a
   message naming `unknown_outcome`, `fail` and `succeed`: the run stops at an incident and no response is written.
   Elsa 3 silently stopped and answered 200; this deliberately differs (see SC-002).

### User Story 2 - A reusable Complete with an expression outcome completes with what Elsa 3 completed with (Priority: P1)

Any Complete in a reusable workflow, at any depth, whose outcomes are a JavaScript expression converts. At run time it
completes with the outcomes the value names.

**Independent Test**: Import, publish and run a reusable workflow with declared outcomes `a` and `b` whose Complete
script returns each accepted value, called from a flowchart that routes on every port.

**Acceptance Scenarios**:

1. **Given** the script returns `"a"`, **When** it runs, **Then** the activity completes with `a` only.
2. **Given** the script returns `["a", "b"]` or `["b", "a", "b"]`, **When** it runs, **Then** the activity completes
   with `a` and `b`.
3. **Given** the script returns `null`, returns `undefined`, returns nothing, or returns `"Done"`, **When** it runs,
   **Then** the activity completes with `Done`.
4. **Given** the script returns `["a"]`, **When** it runs, **Then** it completes with `a`, as for `"a"`.
5. **Given** the script has no `return` and ends with the expression `getOutcome()`, **When** it runs, **Then** that
   expression's value is used, as in Elsa 3.

### User Story 3 - A value that names no declared outcome fails clearly (Priority: P1)

When the value names an outcome the workflow does not declare, or is no outcome at all, the run stops at the converted
Complete with an incident whose message names the value and the declared outcomes, instead of silently going on.

**Acceptance Scenarios**:

1. **Given** the script returns `"c"` (undeclared), `"A"` (wrong letter case), `" a"` or `""`, **When** it runs,
   **Then** it faults and no Complete runs. The message names the value and the declared outcomes `Done`, `a`, `b`.
2. **Given** the script returns `[]`, `["a", "c"]` or `["a", 1]`, **When** it runs, **Then** it faults the same way.
3. **Given** the script returns `42`, `true` or an object, **When** it runs, **Then** it faults. Elsa 3 would have
   completed with `Done`; the converter does not copy that.

### User Story 4 - A plain workflow finishes with the value's outcome (Priority: P2)

In a workflow that is not reusable, a Complete in the root flowchart whose outcome is an expression converts to the
same Switch, whose cases each `finish` with one declared outcome.

**Acceptance Scenarios**:

1. **Given** a plain workflow declaring `a` whose Complete script returns `"a"`, **When** it runs, **Then** the workflow
   finishes with outcome `a`.
2. **Given** the same script returns `["a", "Done"]`, **When** it runs, **Then** the workflow faults with a message that
   a workflow that is not reusable finishes with one outcome.
3. **Given** the Complete is not in the root flowchart, **When** converted, **Then** it is refused as a literal
   Complete there is refused today.

### User Story 5 - What stays refused, with guidance (Priority: P2)

**Acceptance Scenarios**:

1. **Given** the outcomes are a Liquid or C# expression, **When** converted, **Then** it stays refused with
   `ELS3-ACTIVITY-UNSUPPORTED-MODE` and guidance to name the outcomes literally or use JavaScript.
2. **Given** a JavaScript outcome whose result cannot be preserved as one value (it ends with a statement that is
   neither a `return` nor an expression), **When** converted, **Then** it is refused with the guidance the expression
   conversion gives elsewhere.
3. **Given** the JavaScript calls a function the conversion refuses elsewhere, **When** converted, **Then** it is refused
   here the same way.

### Edge Cases

- **More declared outcomes than the cap.** With more than four outcomes (declared ones plus `Done`), list values are not
  lowered: there is one case per single outcome, a list value faults at run time with a message that names the cap, and
  the conversion warns about it (FR-006). A single value still converts.
- **A declared outcome named `Done`.** It is the same outcome as the natural `Done`; it is counted once.
- **A declared outcome spelled `done`.** It is refused, as a literal `done` is refused today (the key collision with
  `Done`).
- **No declared outcomes.** The only outcome is `Done`. A value of `null`, `undefined` or `"Done"` converts; any other
  value faults, with guidance to declare the outcome.
- **The expression has a side effect.** It runs once, as in Elsa 3.
- **A Complete inside a container of a reusable workflow** (a Sequence, a loop body, a Switch case). It converts the
  same way: the Elsa 4 Complete ends the reusable activity from any depth.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: A Complete whose `Outcomes` is a JavaScript expression MUST convert to one Elsa 4 Switch in MatchFirst
  mode. The Switch keeps the Complete's node id, name and position, so incoming connections and journal identity stay.
- **FR-002**: The outcome set is the workflow's declared outcomes plus `Done`, distinct and compared exactly. In a
  reusable workflow the Switch has one case per non-empty subset of the outcome set when it has at most four members (at
  most 15 cases); above that, one case per single outcome. In a workflow that is not reusable it has one case per single
  outcome. Each case's body is a literal Complete with that subset, converted as a literal Complete is today (graph
  Complete in a reusable workflow, `finish` in a plain one).
- **FR-003**: The Switch value MUST evaluate the Elsa 3 expression exactly once, with Elsa 3's script semantics: a
  top-level `return` returns the value, and otherwise the last expression's value is the value.
- **FR-004**: The value MUST map to a case as follows:
  - `null` or `undefined` → `Done`;
  - a string → that one outcome, compared exactly, with no trimming and letter case kept;
  - a list whose items are all strings → the set of those outcomes, duplicates dropped, order ignored; one item is the
    same as that string.
- **FR-005**: Any other value MUST make the value script throw, before any Complete runs, with a message that names the
  Complete, the value, and the outcomes it may name. Elsa 4 handles it as it handles any input expression that throws:
  the run stops at the Switch with a retryable input-failure incident (`SchedulerWorkPoisoned`) carrying that message. This
  spec calls that a fault. This covers an outcome not in the outcome set, an empty
  list, a list with a non-string item, a number, a Boolean and an object.
- **FR-006**: Where lists are not lowered (the cap in FR-002, or a workflow that is not reusable), a list value of more
  than one outcome MUST fault with a message that says why. Above the cap the conversion MUST also emit a warning on the
  Complete that list values will fault, with guidance to declare fewer outcomes or complete with literal outcomes.
- **FR-007**: The reusable activity MUST declare every outcome in the outcome set, so a caller has a port for each
  outcome the expression may name. The existing outcome diagnostics (undeclared outcome, unreached outcome, `done`
  collision) MUST apply to those outcomes as they apply to literal ones.
- **FR-008**: The composed script MUST go through the same JavaScript conversion as every other converted script
  (host-function mapping, input and variable reads, the strict-mode check), so an expression that would be refused
  elsewhere is refused here too.
- **FR-009**: An outcome expression in a language other than JavaScript, or a JavaScript outcome whose value cannot be
  preserved as one value, MUST stay refused with `ELS3-ACTIVITY-UNSUPPORTED-MODE` and guidance.
- **FR-010**: Placement rules MUST stay as they are: End is unchanged, and in a workflow that is not reusable a Complete
  outside the root flowchart stays refused.
- **FR-011**: Literal-outcome conversions MUST stay byte-identical.
- **FR-012**: The converter documentation (`extensions/Elsa3/src/Mapping/README.md`) MUST describe the conversion, the
  cap, the value mapping and the run-time fault.

### Key Entities

- **Expression outcome**: the Elsa 3 `Outcomes` input of a Complete, bound to a JavaScript expression.
- **Outcome set**: the workflow's declared outcomes plus `Done`; every outcome the converted Complete may complete with.
- **Outcome case**: one case of the lowered Switch, keyed by one subset of the outcome set, whose body is a literal
  Complete with that subset.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The original `composition-workflow-as-activity-sub.json` and `-root.json` convert and publish with no error
  diagnostic, once spec 1244 is merged for the rest of the sub.
- **SC-002**: On the Migration host, `workflow-as-activity-tests.json` passes its `succeed` and `fail` cases with the
  original definitions. Its `unknown` case (Elsa 3: no response, 200) now stops at an incident; S-15 adjusts that case's
  expectation to the stopped run, with migration guidance that an outcome the workflow does not declare now faults.
- **SC-003**: Run tests cover every accepted value shape in FR-004 and at least four rejected values in FR-005, each
  completing with the outcomes Elsa 3 completed with or faulting with the stated message.
- **SC-004**: Every existing Complete and End conversion and run test passes unchanged.

## Assumptions

- Elsa 3 behaviour is taken from elsa-core `release/3.6.3`: `Complete.ExecuteAsync`, `InterpretOutcomes`, and the
  flowchart's ordinal port match (`Flowchart.Tokens`, `ConnectionsExtensions.OutboundConnections`).
- Elsa 4 already supports a reusable Complete with one literal outcome or several (spec 1208 FR-029), a MatchFirst
  Switch with case bodies, and `finish` inside a Switch case body. No engine, contract or Studio change.
- A script that throws in a Switch value stops the run with an input-failure incident carrying the thrown message
  (verified by the run tests; the same holds for every converted expression).
- Pre-stable: no compatibility shim; affected fixtures are regenerated.
