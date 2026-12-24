# Feature Specification: An Elsa 3 Switch whose mode is set by an expression converts to one Elsa 4 Switch

**Feature Branch**: `agent/claude/3052-switch-mode-expression`

**Created**: 2026-11-29

**Status**: Implemented — PR #6270; approved by the coordinator 2026-11-29 (option C); amended 2026-12-10 for a kernel host (#6726, see "On a kernel host")

**Input**: Part of initiative #3052, a parity gap listed in #1152. The S-15 JTest corpus (PR #5662) has an Elsa 3 Switch
whose mode is chosen per request. The converter refuses it, so S-15 replaced the mode with a literal `MatchFirst` in
`adjusted/branching-flows.json`. The coordinator asked for this mode to be supported, so that real migrations convert
it too.

## Problem

The JTest workflow `branching-flows.json` has a Flowchart with a structured Switch `SwitchACtivity1`. Its two cases each
hold a small flowchart with one WriteLine, and its default holds a third:

| Case | Condition |
|---|---|
| `Case1` | `getHttpRequestBody().flow.switch.case === 1 \|\| getHttpRequestBody().flow.switch.runBothCases` |
| `Case2` | `getHttpRequestBody().flow.switch.case === 2 \|\| getHttpRequestBody().flow.switch.runBothCases` |

Its mode is the JavaScript `return getHttpRequestBody().flow.switch.mode`. The caller sends
`{ "flow": { "switch": { "runBothCases": true, "mode": "MatchAny" } } }` and Elsa 3 runs both case WriteLines. With
`"mode": "MatchFirst"` it runs only `Case1`'s. The suites `switch-match-any-mode-tests.json` and
`switch-match-first-mode-tests.json` check both, by the same activity ids (`1654437cff29b1b`, `2e0b6971df4cb048`,
`81558ceaf1167345`).

An Elsa 4 Switch fixes its mode when the workflow is published, so the converter refuses this Switch with
`ELS3-ACTIVITY-UNSUPPORTED-MODE`: "The switch mode is set by an expression; Elsa 4 needs the mode when the workflow is
published." The whole workflow cannot be imported.

What Elsa 3 (3.6.3) does at run time:

1. It evaluates **every** case condition, in case order, in both modes. A case matches when its condition is `true`.
2. It reads the mode once. `null` (a script returning nothing) is the enum default, `MatchFirst`. The names
   `MatchFirst` and `MatchAny`, and the numbers `0` and `1`, convert. Any other value either faults the activity or,
   for a number such as `2`, silently behaves as MatchAny.
3. MatchFirst runs the first matching case; MatchAny runs every matching case. With no match, the default runs.

## Options

**A. Decision plus two Switches** (the recommendation in the brief). The converter replaces the Switch with a decision on
the mode, routing to a MatchAny Switch and a MatchFirst Switch with the same cases, both connected to the same next steps.

- Case bodies are duplicated. Activity ids must be unique, so one copy gets new ids. In the example, either the
  MatchFirst suite or the MatchAny suite then sees ids it does not expect, and a real migration loses the identity of
  one copy's activities in its journal, incidents and bookmarks.
- The decision is a flowchart construct. A Switch inside a Sequence or a loop body needs a different shape (an If
  wrapping two Switches).
- Both copies connect to the same successors. A join after them has one more incoming path, which never fires
  together with its twin, so join analysis has to prove the two copies exclusive.

**B. The Elsa 4 Switch reads its mode at run time.** A new structure mode makes `mode` a structure input pinned before
activation, like the case conditions.

- One node, ids kept, the mode read once.
- An engine, contract and Studio change: the structure schema, the navigator, the compiler's input contract, the
  designer and the schema docs. MatchAny lets several outcomes fire, so publish-time analysis must treat every such
  Switch as an inclusive fork anyway, and an author gains a knob that only migrated workflows need.

**C. One MatchAny Switch whose case conditions carry the mode** (chosen). The converter keeps the single Switch, sets
it to MatchAny, and gives each case a condition that reads the mode:

- mode MatchAny: the case's own condition;
- mode MatchFirst: the case's own condition, and none of the earlier cases' conditions.

Under MatchFirst exactly the first matching case is selected, so a MatchAny Switch selects what Elsa 3's MatchFirst
selected. An unknown mode throws, and the Switch faults with a message naming the mode.

- One node, ids kept, any container, no engine change.
- Publish-time analysis sees an inclusive fork, which is the true worst case: MatchFirst selects a subset of what
  MatchAny may select.
- The cost is repetition. Each case evaluates the mode and then every case condition, in order, as Elsa 3 did once
  for the whole switch. So the mode and the conditions are read once per case instead of once. Conditions and modes are
  reads of the request, variables or inputs, so the repetition changes nothing observable unless a condition or the mode
  has a side effect or gives a different answer each time, such as a random number or the clock (FR-009). Because
  every case evaluates every condition, a later condition that faults still faults the switch under MatchFirst, as in
  Elsa 3.

C is chosen because it needs no engine change, keeps every activity id, and works wherever the Switch sits.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - The JTest Switch converts and runs both modes (Priority: P1)

An engineer migrates `branching-flows.json` unchanged. It converts and publishes, and each request runs the cases Elsa 3
ran, under the same activity ids.

**Why this priority**: It is the failing corpus case and the demo's first migration run.

**Independent Test**: Convert the original `branching-flows.json` with the S-15 run set and run both Switch suites.

**Acceptance Scenarios**:

1. **Given** the original `branching-flows.json`, **When** it is converted and published, **Then** there is no error
   diagnostic for `SwitchACtivity1`.
2. **Given** that workflow, **When** a request sends `mode: "MatchAny"` with `runBothCases: true`, **Then** both case
   WriteLines run once, the default does not, and the flowchart continues once to its successor.
3. **Given** the same workflow, **When** a request sends `mode: "MatchFirst"` with `runBothCases: true`, **Then** only
   `Case1`'s WriteLine runs.

### User Story 2 - A Switch with an expression mode follows Elsa 3's selection (Priority: P1)

Any structured Switch or FlowSwitch whose mode is a JavaScript expression converts. At run time it selects the cases
Elsa 3 selected for that mode value.

**Independent Test**: Import, publish and run Switches whose mode script returns each accepted value, and check the
selected cases and outcomes.

**Acceptance Scenarios**:

1. **Given** cases `a` (true), `b` (false), `c` (true) and a default, **When** the mode evaluates to `MatchAny` or `1`,
   **Then** `a` and `c` run and the Switch completes with `a` and `c`.
2. **Given** the same cases, **When** the mode evaluates to `MatchFirst`, `0`, `null` or `undefined`, **Then** only `a`
   runs.
3. **Given** no case matches, **When** the Switch runs in either mode, **Then** the default runs.
4. **Given** a FlowSwitch in a flowchart, **When** the mode evaluates to MatchAny, **Then** every matching case's
   connection is followed; under MatchFirst only the first.

### User Story 3 - An unknown mode fails clearly (Priority: P1)

When the mode evaluates to anything other than an accepted value, the Switch faults at run time with a message that
names the value and the accepted ones, rather than picking a mode.

**Acceptance Scenarios**:

1. **Given** a mode script that returns `"Sometimes"`, **When** the Switch runs, **Then** it faults, no case or default
   runs, and the incident message names `Sometimes`, `MatchFirst` and `MatchAny`.
2. **Given** a mode script that returns `2`, **When** the Switch runs, **Then** it faults the same way. Elsa 3 would have
   behaved as MatchAny; the converter does not copy that accident.

### User Story 4 - What stays refused, with guidance (Priority: P2)

A mode the converter cannot carry is refused with `ELS3-ACTIVITY-UNSUPPORTED-MODE` and guidance, as before.

**Acceptance Scenarios**:

1. **Given** a mode in a language other than JavaScript (for example Liquid or C#), **When** converted, **Then** it is
   refused with guidance to use a literal mode or a JavaScript mode.
2. **Given** a JavaScript mode whose result cannot be preserved as one value (it ends with a statement that is neither a
   `return` nor an expression), **When** converted, **Then** it is refused with guidance.
3. **Given** a case body that is unsafe in a MatchAny Switch (a Break or Done outcome that escapes it, or a case label
   `Break` or `Done`), **When** the mode is an expression, **Then** it is refused exactly as it is for a literal
   MatchAny mode, because the converted Switch is MatchAny.

### Edge Cases

- **No cases.** The mode decides nothing. The Switch converts as MatchFirst, and the mode is not evaluated. A warning
  says that an invalid mode no longer faults this Switch.
- **A case whose condition is absent or blank.** It is false, as today; it still counts as an earlier case for the
  MatchFirst rule, and being false it never blocks a later case.
- **Literal `true` / `false` conditions.** They carry as literals in the composed conditions.
- **Whitespace around a mode name.** `" MatchAny "` is accepted, as Elsa 3's `Enum.Parse` trimmed it. Names match
  case-insensitively, as the converter already reads a literal mode; Elsa 3 faulted on `"matchany"`, so this is a
  deliberate leniency.
- **A condition or mode with a side effect** (it writes a variable, for example), **or one that changes between
  reads** (a random number, the clock). See FR-009.
- **A later condition that faults.** Elsa 3 evaluated every condition before choosing by mode, so the switch faulted
  even when an earlier case matched under MatchFirst. Every converted case condition evaluates all conditions, so it
  faults the same way.
- **A blocking case body.** Under both modes the selected bodies run as MatchAny bodies run; with one selected body this
  is the same as MatchFirst.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: A Switch or FlowSwitch whose `Mode` is a JavaScript expression MUST convert to one Elsa 4 Switch in
  MatchAny mode, with the same cases, labels, case ids, bodies and default as a literal-mode conversion. No activity is
  added, duplicated or renamed.
- **FR-002**: Each case MUST get a Boolean condition that evaluates the Elsa 3 mode (an input, which Elsa 3 evaluated
  before the activity ran, so an invalid mode faults before any condition), then every case condition in case order,
  and then gives:
  - for MatchAny, the case's own condition;
  - for MatchFirst, true only when this case is the first whose condition holds.
  Conditions are read with JavaScript truthiness, as the literal-mode conversions read them.
- **FR-003**: The mode MUST be evaluated with Elsa 3's script semantics: a top-level `return` returns the mode, and
  otherwise the completion value of the last expression is the mode, as the expression rewriter preserves it elsewhere.
- **FR-004**: Accepted mode values: `MatchFirst` / `MatchAny` as strings (trimmed, case-insensitive), `0` / `1` as
  numbers or strings, and `null` or `undefined`, which mean MatchFirst.
- **FR-005**: Any other mode value MUST make the Switch fault at run time with a message naming the Switch, the value
  and the accepted modes. No case or default runs.
- **FR-006**: A mode expression in a language other than JavaScript, or a JavaScript mode whose result cannot be
  preserved as one value, MUST stay refused with `ELS3-ACTIVITY-UNSUPPORTED-MODE` and guidance.
- **FR-007**: The existing MatchAny case-body safety checks (label `Break` / `Done`, escaping Break or Done outcomes)
  MUST apply to an expression-mode Switch, with their existing guidance.
- **FR-008**: The composed conditions MUST go through the same JavaScript conversion as every other converted script
  (host-function mapping, variable reads, strict-mode check), so a mode or condition that would be refused elsewhere is
  refused here too.
- **FR-009**: The converter MUST state, in the migration guidance for the Switch, that an expression mode and the
  conditions are read once per case and must give the same result each time. No new refusal is added for side effects
  or changing values; the existing script checks apply.
- **FR-010**: A Switch with no cases and an expression mode MUST convert as MatchFirst, with a warning that the mode is
  no longer evaluated.
- **FR-011**: Literal-mode conversions MUST stay byte-identical.
- **FR-012**: The converter documentation (`extensions/Elsa3/src/Mapping/README.md`) and the mapping reference MUST
  describe the expression-mode conversion.

### Key Entities

- **Expression mode**: the Elsa 3 `Mode` input of a Switch or FlowSwitch, bound to a JavaScript expression rather than a
  literal.
- **Mode-guarded case condition**: the Elsa 4 Boolean condition of one case, composed of every case condition, the
  mode, and the case's position.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The original `branching-flows.json` converts and publishes with no error diagnostic; S-15 drops its
  MatchFirst adjustment for this Switch.
- **SC-002**: On the Migration host, `switch-match-any-mode-tests.json` and `switch-match-first-mode-tests.json` pass
  with the original definition.
- **SC-003**: Run tests cover every accepted mode value and two rejected ones, each selecting the cases Elsa 3 selects
  or faulting with the stated message.
- **SC-004**: Every existing Switch conversion and run test passes unchanged.

## On a kernel host

*Amendment of 2026-12-10 (#6726).* The converted Switch is one `MatchAny` Switch whose case conditions read the mode
(option C), so a kernel host runs it as spec 1233 says for `MatchAny` (see "On a kernel host" there). Every case
condition, with the mode it reads, is evaluated before any branch starts, so an unknown mode faults the Switch before a
case or the default runs, and the run's fault names the value ("Switch 'route' has mode \"Sometimes\" …"). Tests:
`SwitchMatchAnyRunTests` and the FlowSwitch case of `ExplicitOutcomesRunTests`, on a kernel host.

## Assumptions

- Elsa 3 behaviour is taken from elsa-core `release/3.6.3`: `Switch.ExecuteAsync`, `FindMatchingCasesAsync` and
  `ObjectConverter`'s enum conversion.
- MatchAny with case bodies is already supported (S-12, `SwitchMatchAnyRunTests`); this spec reuses it.
- Engine behaviour is unchanged. No Studio change.
- Pre-stable: no compatibility shim; affected fixtures are regenerated.
