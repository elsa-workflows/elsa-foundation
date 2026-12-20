# Feature Specification: Run JavaScript reads and writes workflow state on the kernel host

**Feature Branch**: `claude/6792-kernel-js-variables-52791e`

**Created**: 2026-12-11

**Status**: Implemented — [#6871](https://github.com/elsa-workflows/elsa-foundation/pull/6871)

**Input**: #6792. A Run JavaScript body on the default (kernel) host cannot read or write workflow variables, outputs,
the correlation id or the instance name.

**Interim piece of ADR 0101 slice 3 (#6779).** Slice 3 moves Run JavaScript from its Native twin into its module class.
This spec does only the part that gives a script its workflow state, now, on today's engine. Slice 3 keeps this spec's
acceptance tests as acceptance criteria ("workflow variables are usable in JavaScript"), reviews the wiring, and owns
the final contract shape (ADR 0101 section 5 has no variable surface for a leaf yet). Nothing here is meant as the
settled design of that contract.

## Problem

An author has a workflow variable `Total` and a Run JavaScript step whose body is `variables.Total = variables.Total * 0.9`
(the form specs 1222 and 1231 give converted Elsa 3 scripts). On the default host, publishing is refused:

> Run JavaScript can't read or write workflow variables on this host yet. Pass the values the script needs through its
> Arguments (args), and use its Result instead of writing a variable.

The same holds for a script that reads `getVariable('Total')`, writes `setVariable('Total', 1)`, or uses
`workflowState.setOutput`, `workflowState.setCorrelationId` or `workflowState.setInstanceName`. Those last ones are not
refused at publish but fault when they run (`javascript.failed`), because the script gets no `workflowState`. Rewriting
a script into arguments and captures does not work when it writes several variables, writes conditionally, or computes
the name it writes.

## How reads and writes behave (settled from the ADRs)

ADR 0099 keeps ADR 0089 and ADR 0090 for the kernel ("a step's unit of work commits with its turn"). This answers the
open question in #6792: ADR 0090 holds for script bodies on the kernel. In detail:

- **Reads** (ADR 0089, ADR 0090 decision 3): `variables.x`, `variables['x']` and `getVariable('x')` read the variable
  visible where the step runs, nearest scope first. A computed name resolves the same way at run time. A name that is
  no visible variable reads `undefined`. A variable this host does not map (a transient one) faults the step when the
  script reads it.
- **Writes** (ADR 0090 decision 3 and amendment): assignment, `setVariable`, a compound form and a change made to a value
  read all write. A computed write is allowed. A loop's item and index are read-only: a change to one throws where the
  script makes it. An undeclared name faults the step.
- **Commit** (ADR 0090 decision 6): the script's writes are applied in the step's own commit, with its result and its
  captures, never before the step completes. Within that commit the script's writes apply first and the captures last,
  so a capture of the same variable wins. A write of the value already held changes nothing. A step that faults or is
  cancelled applies none of its writes. Each attempt is a new step that reads the committed values again.
- **Null contracts and lost updates** (specs 1221, 1232): a script's write meets the same null contract and the same
  lost-update rule as a Set Variable or a capture of that variable.
- **Ordering** (ADR 0090 decision 7): an inline step reads and commits in one turn, so no other step commits between
  its reads and its writes. A script placed in the background stays refused (spec 1230).
- **Closed scopes** (spec 1241): a script in a reusable activity's body sees only its body's inputs and variables, and
  writes only its body's variables. It has no `workflowState`: publication refuses a direct use there (VF-STATE-002),
  and an indirect one (a computed member) reaches a surface that refuses every call, so the step faults.
- **Workflow state** (spec 1234): `workflowState.setOutput(name, value)` sets a workflow output, and
  `workflowState.setCorrelationId(id)` and `workflowState.setInstanceName(name)` set the instance's labels, each with the same rules and
  faults as the Set Output, Set Correlation Id and Set Instance Name steps, committed with the step.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - A converted script updates a variable a later step reads (Priority: P1)

An author publishes a workflow whose Run JavaScript body discounts `Total` and whose next step reads `Total`. The run
gives the discounted value to the next step.

**Independent Test**: map and run a workflow on the kernel engine with the host's script engine; read the variable
after the run and the value a later step saw.

**Acceptance Scenarios**:

1. **Given** `Total` is 100, **When** a script runs `variables.Total = variables.Total * 0.9` and a later step reads `Total`, **Then** that step reads 90.
2. **Given** a script that reads `getVariable('Total')` and returns it, **When** it runs, **Then** its result is the variable's value.
3. **Given** a script that calls `setVariable('Status', 'done')`, **When** it runs, **Then** `Status` is `done` after the step.
4. **Given** a script that writes a variable and then throws, **When** it runs, **Then** the step faults and the variable keeps its old value.
5. **Given** a script inside a loop that assigns the loop's item, **When** it runs, **Then** the step faults and nothing is written.

### User Story 2 - A script sets the workflow's output, correlation id and instance name (Priority: P1)

**Acceptance Scenarios**:

1. **Given** a script that calls `workflowState.setOutput('Result', 42)`, **When** the workflow finishes, **Then** its output has `Result` 42.
2. **Given** a script that calls `workflowState.setCorrelationId('order-7')` and `workflowState.setInstanceName('Order 7')`, **When** it runs, **Then** the instance has that correlation id and that name.

### User Story 3 - Publishing no longer refuses such a script (Priority: P1)

**Acceptance Scenarios**:

1. **Given** a workflow whose Run JavaScript reads or writes a workflow variable, **When** it is published on the default host, **Then** it is not refused.
2. **Given** the same script placed in the background, **When** it is published, **Then** it is still refused, by publication's background eligibility rule (spec 1230), which this spec does not change (covered by `BackgroundEligibilityPublicationTests`).

### Edge Cases

- A script that writes a variable that the step also captures into: the capture wins.
- A script that writes `null` to a number variable: the null contract faults the step, or writes the default under DefaultOnNull.
- A script in a reusable body that names a workflow variable of its caller: it reads `undefined` and its write faults.
- A script that sets a correlation id that is not a string: the step faults, as Set Correlation Id does.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: On the default host, a Run JavaScript body MUST read the variables visible where its step runs, by literal and by computed name, nearest scope first.
- **FR-002**: Its writes MUST apply in the step's own commit and never when the step faults or is cancelled.
- **FR-003**: Its writes MUST meet the variable's null contract and the node's lost-update mode, and apply before the node's captures.
- **FR-004**: A loop's item and index MUST be read-only to the script; a write to an undeclared or unmapped name MUST fault the step before its commit.
- **FR-005**: `workflowState.setOutput`, `.setCorrelationId` and `.setInstanceName` MUST set the output and labels with the rules of the matching intrinsic, committed with the step; reading them back in the same script MUST see the value set.
- **FR-006**: In a reusable activity's body the script MUST see and write only the body's variables, and every `workflowState` call MUST fault the step.
- **FR-007**: Publishing on the default host MUST no longer refuse a Run JavaScript because its body uses workflow state; a background placement MUST stay refused by publication (spec 1230, unchanged).
- **FR-008**: The change MUST be marked in code and in the PR as an interim piece of ADR 0101 slice 3, with the acceptance tests named so slice 3 can keep them.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A workflow whose script discounts `Total` from 100 publishes on the default host and a later step reads 90.
- **SC-002**: Every acceptance scenario above has a unit test that passes.
- **SC-003**: The refusal text "can't read or write workflow variables on this host yet" appears nowhere in the product.

## Assumptions

- The skipped integration tests in `Elsa3.Activities.Design.Import.Integration.Tests` that cite #6664 also need the run
  read to report variable values (`RootVariableFrame`), a separate gap. This spec does not un-skip them; it adds unit
  tests on the kernel host instead. Un-skipping them stays with #6792's remaining done-when and slice 3.
- `workflowState.getInstanceName()` reads the current instance name, including a name committed by an earlier step
  before a restart (#6873). A pending assignment or explicit clear in the current step takes precedence. An unnamed
  instance returns null. `getCorrelationId()` reads the instance's correlation id.
- Container-declared variables (a Sequence's or a Flowchart's own) stay refused on the kernel; that is slice 4's.
