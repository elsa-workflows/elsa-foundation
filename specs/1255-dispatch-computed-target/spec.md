# Feature Specification: Dispatch a workflow chosen by an expression

**Feature Branch**: `claude/3052-computed-dispatch-target-1b76d9`

**Created**: 2026-12-07

**Status**: Implemented — 2026-12-07. Approved by the #3052 coordinator on 2026-12-07, with the architect's answers under *Clarifications*. The architect approved the amendments to ADR 0043 and ADR 0040 that FR-007 is built on, on 2026-12-08 ([approval](https://github.com/elsa-workflows/elsa-foundation/pull/6637#issuecomment-7512343155)).

**Initiative**: part of #3052 (Elsa 3 to Elsa 4 conversion).

**Input**: GitHub issue #6635, "Dispatch a workflow chosen by an expression (computed target)".

## Problem

`DispatchWorkflow` can only start a workflow whose id is a literal. When the parent is published, the target is
resolved to one exact executable and pinned into the parent (specs 096 and 097, `DispatchPinSource`).

Elsa 3 looked the workflow up each time the activity ran, so an expression could choose it. Hosts use that to select a
workflow by configuration.

Example. An Elsa 3 workflow has an Execute Workflow step whose `workflowDefinitionId` is:

```javascript
return getAcmeSettings().handlerId;
```

The setting holds `acme-handle-order` in one environment and `acme-handle-return` in another.

Today the conversion refuses the step with `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`. Its guidance is to put a Switch in
front with one literal copy of the step per known id. That fails in three ways:

- The migrating engineer needs every id. The ids are in host configuration, not in the workflow export.
- Every copy must be published in every environment, so `acme-handle-return` must exist where only
  `acme-handle-order` is used.
- The step, its inputs and its captures are multiplied by the number of ids.

The same holds for an author working in Elsa 4 directly: there is no way to start a workflow named by a setting.

## Goal

An author can let an expression choose the workflow a `DispatchWorkflow` starts, and an Elsa 3 definition that does so
converts without restructuring.

A literal target stays as it is today in everything but one point: its pin, its dependency, its input check and its
stored form do not change. The one point is which publications count for it (FR-004): those of the parent's tenant
and, new, those published without a tenant, so that a literal and a computed target follow one rule.

## What the publication-time pin guarantees today

This is the frame of the specification. Each row is a guarantee a literal target has today, with its source, and what
this specification does with it when the target is computed. "Unchanged" means the same rule applies and the same code
path can serve it.

| # | Guarantee for a literal target | Source | For a computed target |
|---|---|---|---|
| G1 | **Which version runs.** The parent runs the exact child executable that was published when the parent was published. Republishing the child does not change a published parent. | 096 FR-006, FR-007 and research decision 4 ("re-resolving at run time silently mutates published behaviour"); 097 FR-003, research decision 11 | **Changed, by design.** The child that runs is the one published when the step runs (FR-005). It is recorded with the step (FR-007), so one dispatch never changes version afterwards. |
| G2 | **The target exists.** Publication refuses a target that is not published, or that has more than one live published executable. | 096 research decision 2; 097 FR-001, FR-002; `DispatchPinSource` | **Moved to run time.** The same rule is applied when the step runs. A target that fails it faults the step (FR-008). |
| G3 | **Tenant.** Only a workflow published in the publication request's tenant can be pinned. | 097 FR-001, research decision 12; `DispatchPinSource` | **Moved to run time, and one rule for both.** Only a workflow published in the parent's tenant, or published without a tenant, can be chosen: the rule the runtime applies to a start in a named tenant (FR-004). A literal target is pinned under the same rule, so a literal may now name a workflow published without a tenant. A workflow of another tenant is never eligible. |
| G4 | **Inputs fit the child.** A literal input map is checked against the child's declared inputs at publication. A map built by an expression is checked when the step runs, before the dispatch is committed. A child executable without a current input contract is refused. | 097 FR-004, FR-005, FR-006, FR-008 | **Run time only.** No input check at publication, because there is no child to check against. The existing run-time check runs in full before the dispatch is committed (FR-006). |
| G5 | **Dependency and behavioural identity.** The parent executable lists the child as a dependency, and the parent's behavioural hash covers the child's hash. | 097 FR-009, FR-010, FR-011 | **Not given.** A node with a computed target contributes no dependency. The parent's hash covers the target expression, not the workflows it can name (FR-010). |
| G6 | **The child stays available.** A published parent keeps its pinned child executable alive after the child is republished or unpublished. | 097 FR-012 to FR-015; ADR 0040 | **Given by the dispatch record** (FR-007). Until the step commits, the target is kept by its own publication. From the commit until the dispatch ends, the dispatch record keeps the executable it names. |
| G7 | **Authority to start a child that is no longer published.** The parent's dependency edge authorizes the start. | 097 research decision 6, FR-015; ADR 0043 | **Given by the dispatch record** (FR-007). The committed record authorizes the start of the exact executable it names, also after the publication was replaced or retired. |
| G8 | **No runaway recursion.** Publication refuses an exact cycle of executables. A run-time limit of 32 nested dispatches bounds every other chain. | 097 FR-019 to FR-026 | **The run-time limit only.** Publication cannot see a cycle through a computed target. The nesting limit applies unchanged and is what stops it (FR-011). |
| G9 | **Publish order.** A child must be published before a parent that names it. | Follows from G2; `WorkflowExecutableTargetNotPublishedException`; the Elsa 3 import retries in rounds (#6315) | **No order.** The parent can be published before any workflow its expression can name. |
| G10 | **Checkpoint and recovery.** One checkpoint commits the step's completion or wait, the dispatch record and the intent to start the child. The child's id follows from the parent execution and the step's invocation, so a redelivery starts no second child. | 096 FR-009 to FR-013; ADR 0020 | **Unchanged.** The executable that was chosen is part of the same checkpoint. Delivery after the commit never chooses again (FR-007). |
| G11 | **Lineage.** The child inherits tenant, partition, authority, run kind, test scope and (unless overridden) correlation id from the parent. | 096 FR-015, FR-016; 097 FR-007 | **Unchanged.** |
| G12 | **Start refusal by the host.** A host start-deny policy and a retired publication refuse a start before any child state exists. | 097 FR-016 to FR-018 | **The deny policy is unchanged.** A publication retired after the step committed its record no longer refuses that child's start (G7, FR-007); a fresh start and a literal target are as before. |
| G13 | **Secret safety.** A secret reference cannot be the target, because the target is read at publication. Inputs and correlation id refuse a secret because the activity stores them. | Spec 188 FR-001 (`VF-ACT-012`); `RefusesSecretBinding` on `DispatchWorkflow` | **Still refused.** The reason changes: the chosen id is stored in the dispatch record (FR-012). |
| G14 | **Awaited dispatch.** The parent waits, and reads the child's outputs from `Output` and its end state from `Status`. No output name is checked against the child at publication. | Spec 1245 FR-001 to FR-004 | **Unchanged** (FR-013). |
| G15 | **Bulk dispatch.** The `Dispatch` slot holds an ordinary `DispatchWorkflow` node, so every rule above applies to it. | Spec 1242 FR-003, SC-004 | **Unchanged for the activity** (FR-014). The Elsa 3 conversion of a bulk dispatch with a computed target builds each item's inputs without the target's declared inputs (FR-021). |
| G16 | **BPMN call activity.** A call activity runs a bound `DispatchWorkflow` node. Import writes a literal id and never resolves it. | Spec 231 D5 | **Unchanged.** A bound node may have a computed target (FR-015). |
| G17 | **Authoring.** Studio offers the workflows that can be pinned, through the generic options editor. | 096 FR-004, FR-005 | **The generic expression editor**, with no list (FR-016). |
| G18 | **Test runs.** A test run of the parent starts the published child, inside the parent's test scope. | `DispatchPinSource` (scopes `Published` and `TestRun`); 096 FR-016 | **Unchanged**: the published target is chosen at run time and the child inherits the test scope. |

## Design

### Options considered

**A. A declared candidate set.** The author lists the workflows the expression may select. All are pinned and checked
at publication. A value outside the set is a run-time failure. This keeps G1 to G9 for every candidate.

**B. An open target.** The expression may name any workflow published in the parent's tenant or published without a
tenant. It is resolved and
checked when the step runs.

**C. Both.** An open target, with an optional candidate list.

### Recommendation: B, an open target

Reasons:

1. **A does not solve the problem.** The ids are in host configuration and differ per environment. A candidate set
   asks the migrating engineer for the same list the Switch guidance asks for, and it asks every environment to publish
   every candidate. An Elsa 3 definition would still not convert without the engineer's knowledge of every id.
2. **An author who knows the set already has the exact, pinned form.** A Switch with one literal `DispatchWorkflow`
   per id gives G1 to G9 today, and it stays supported. A candidate set would be a second way to write that.
3. **One rule per kind of target is easy to explain.** A literal target is pinned when the parent is published. A
   computed target is chosen when the step runs. With C, a computed target would have two version rules, depending on
   whether a list is present.
4. **It matches decisions already taken.** Scripts read variables by name; publish pins the names it can resolve and
   a computed name falls back to a lookup at run time (D-7, ADR 0089). The operator's JavaScript library is run-time
   configuration, not pinned, and recorded per run (spec 1252). A standalone trigger follows the published version and
   captures it at admission (ADR 0043, amendment of 2026-11-06).
5. **A candidate list can be added later without breaking anything.** It would be an optional input on an activity
   whose computed form already works. The reverse (starting with a list and opening it later) changes what authors
   rely on.

What B gives up, stated plainly: G1 changes, G2 to G4 move to run time, G5 and G9 are not given, and G8 rests on the
nesting limit alone. The author is told so, in Studio and at publication (FR-017), and takes the risk knowingly. That
is what safe by default means here (architect, 2026-12-07): the capability is allowed, and its warning cannot be
missed.

The reach of an open target is every workflow published in the tenant; here and below that includes a workflow
published without a tenant (FR-004). An author can already dispatch any of them by
picking it, so the author's reach does not grow. What is new is that a run-time value chooses. An expression that
passes request data straight into the target lets a caller choose which workflow starts. That is the author's
responsibility, as with a Send HTTP Request whose URL is an expression (spec 188, accepted residual). The warning of
FR-017 says so.

### What runs, and when the target is republished

- The step evaluates the target once per execution of the step.
- It chooses the executable published for that definition at that moment.
- That choice is committed with the step. From then on the dispatch is tied to that exact executable.

For a parent run that is already under way when the target is republished:

| Moment of the republish | What the run does |
|---|---|
| Before the step runs | The step starts the new version. |
| After the step committed, before the child started | The child starts on the version the step chose. The dispatch record authorizes that start and keeps that version until the dispatch ends (FR-007). |
| While the child runs | The child finishes on its own version (ADR 0043, invariant 10). |

The same table holds when the target is unpublished instead of republished, with one difference in the first row: the
step faults (FR-008).

The second row is a short window in normal operation, from the step's commit to the delivery of the child start. In
this window the dispatch record authorizes the start and keeps the version (FR-007).

### When the expression names no eligible workflow

The step faults before anything is committed: no dispatch record, no child. This is what Elsa 3 did, and it is what
`DispatchWorkflow` already does for inputs the child does not accept and for the nesting limit. The workflow's
incident strategy decides what happens next.

A new outcome was considered and rejected. In a Flowchart an outcome with no connection ends that path without a
trace, so a misspelt setting would look like a workflow that did nothing.

## Clarifications

### Session 2026-12-07

Answers of the architect (Joey), relayed by the coordinator:

- Q: Does the author declare the workflows an expression may choose? → A: No. The open target is accepted, with no
  required list. Selecting the workflow at run time is powerful and often used. Safe by default means here that the
  author is warned and takes the risk knowingly.
- Q: Which version runs for a computed target? → A: The one published when the step runs. Two version rules on one
  activity are accepted, on condition that the warning says so (FR-017).
- Q: What does the step do when the expression names no eligible workflow? → A: It faults before anything is
  committed, as Elsa 3 did (FR-008).
- Q: Is the warning a conversion finding only? → A: No. It is Elsa 4 behaviour: the author sees it in Studio and at
  publication whenever the target is an expression. The conversion warning repeats it (FR-017, FR-019).
- Q: Does the author acknowledge the warning? → A: No acknowledgement. Elsa 4's warnings (for example
  `ValueFlow/ConcurrentWrite`) are shown and never confirmed, and a confirmation would be a new mechanism for one
  activity. The warning is shown at the field, in the validation list and at every publication.
- Q: Does the Elsa 3 bulk dispatch convert with a computed target? → A: Yes. A refusal is not accepted (FR-021).

Decided by the coordinator:

- Q: Does a recorded decision change? → A: None is reversed. ADR 0043 and ADR 0040 are extended: a committed
  dispatch record authorizes and keeps the executable it chose (FR-007). The pull request of this spec carries the
  amendment text in both ADRs, and the architect approves it there (decided 2026-12-07; this replaces the earlier
  answer that a fallback ships first).

## User Scenarios & Testing *(mandatory)*

Actors: **workflow authors** (choose the target), **operators** (publish and republish workflows, read incidents) and
**migration engineers** (convert Elsa 3 workflows).

### User Story 1 - A setting chooses the workflow to start (Priority: P1)

An author sets the target of a `DispatchWorkflow` to an expression, for example `getAcmeSettings().handlerId`, where
`getAcmeSettings` is a function the host registered. The workflow publishes without any of the possible targets being named. When
the step runs, the workflow the setting names is started.

**Why this priority**: this is the missing capability.

**Independent Test**: Publish a parent whose target is an expression, with no other workflow published. Publish
`acme-handle-order` afterwards. Run the parent with the expression giving `acme-handle-order` and verify that exactly
one child of that workflow runs with the parent's tenant, correlation id and inputs.

**Acceptance Scenarios**:

1. **Given** a parent whose target is an expression and no other published workflow, **When** the parent is
   published, **Then** publication succeeds and the parent executable lists no dependency for that node.
2. **Given** `acme-handle-order` and `acme-handle-return` are published, **When** two runs of the parent evaluate the
   target to one id each, **Then** each run starts a child of the workflow it named.
3. **Given** a parent whose target is a literal that names a workflow published in the parent's tenant only, **When**
   it is published and run, **Then** everything is as before this specification: the same pin, the same dependency,
   the same executable hash.
4. **Given** an expression target that reads a secret, **When** the parent is published, **Then** publication refuses
   it with `VF-ACT-012`.

---

### User Story 2 - A republished target takes effect without republishing the parent (Priority: P1)

An operator republishes `acme-handle-order`. Parents that choose it by expression start the new version from their
next dispatch on. A dispatch that was already committed never starts another version than the one it chose.

**Why this priority**: the version rule is the main difference from a literal target and must be exact.

**Independent Test**: Publish version 1 of the target, run the parent up to a point before the dispatch step,
republish the target as version 2, continue, and verify the child runs version 2. Repeat with the republish placed
after the step's checkpoint and before child delivery, and verify that the child runs version 1 and no child runs
version 2.

**Acceptance Scenarios**:

1. **Given** the target is republished before the step runs, **When** the step runs, **Then** the child runs the new
   version.
2. **Given** the step has committed and the child has not started, **When** the target is republished or unpublished,
   **Then** the child starts on the version the step chose and no child starts on another version; an awaited
   parent takes the child's outcome.
3. **Given** the step's checkpoint is delivered twice, **When** the child start is delivered, **Then** one child
   exists, on the version in the dispatch record.
4. **Given** a finished run, **When** an operator inspects the dispatch, **Then** it shows the definition id the
   expression gave and the exact version that ran.

---

### User Story 3 - A target that cannot be started faults the step (Priority: P1)

The expression gives `acme-handle-retrun`, a misspelt id. The step faults with a message that names the id and the
reason. Nothing was dispatched.

**Why this priority**: with the publication check gone, this is the only place the author learns of a wrong target.

**Independent Test**: Run the parent with the expression giving, in turn: an id no workflow has, an id whose workflow
is not published, an id published only in another tenant and a blank string. Verify one fault per run with the
documented code and reason, no dispatch record and no child. Run it with null and with a number, and verify the
platform's input refusal, no dispatch record and no child.

**Acceptance Scenarios**:

1. **Given** the expression gives an id with no published workflow in the parent's tenant, **When** the step runs,
   **Then** it faults with code `dispatch.target-not-eligible` and reason `not-published`, and the message names the
   id.
2. **Given** the id is published only in another tenant, **When** the step runs, **Then** the fault is the same as in
   scenario 1 and does not reveal that the other tenant has it.
3. **Given** the expression gives a blank string, **When** the step runs, **Then** it faults with reason `no-id`.
   **Given** it gives null or a value that is not text, **Then** the platform refuses the input before the step runs,
   as it does for every required text input (`VF-ACT-004` for null), and nothing is staged.
4. **Given** the target is published and the inputs name something the target does not declare, **When** the step
   runs, **Then** it faults as it does today for a literal target with an input map built by an expression.
5. **Given** an awaited dispatch, **When** the target is not eligible, **Then** the step faults at once and does not
   wait.

---

### User Story 4 - An Elsa 3 definition with a computed target converts (Priority: P1)

A migration engineer converts the Elsa 3 workflow from the Problem section. The Execute Workflow step becomes one
`DispatchWorkflow` with the same expression as its target. The report tells the engineer what to check.

**Why this priority**: this is the blocker in the migration set.

**Independent Test**: Convert an Elsa 3 definition whose Execute Workflow and Dispatch Workflow steps set
`workflowDefinitionId` from JavaScript. Verify the converted definition publishes, has one dispatch node per step,
and that the report carries the warning of FR-019 and no refusal for the target.

**Acceptance Scenarios**:

1. **Given** an Execute Workflow whose `workflowDefinitionId` is a JavaScript expression, **When** it is converted,
   **Then** it becomes an awaited `DispatchWorkflow` with that expression as its target, and warning
   `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED` is raised once for the node.
2. **Given** a Dispatch Workflow with a computed target, **When** it is converted, **Then** the same holds for the
   fire-and-forget form.
3. **Given** the converted definition is imported into a host where none of the possible targets exists, **When** it
   is published, **Then** publication succeeds.
4. **Given** a Bulk Dispatch Workflows with a computed target, **When** it is converted, **Then** it becomes a
   `BulkDispatchWorkflows` whose `Dispatch` node has that expression as its target and inputs built from the item
   alone, with the warnings of FR-019 and FR-021.
5. **Given** a literal target, **When** it is converted, **Then** the result is the same as before this
   specification.

---

### User Story 5 - The author sees what a computed target means (Priority: P2)

In Studio the author switches the target from the list to an expression. The field's description carries a note, the workflow's
validation list shows a warning, and publication reports the same warning. All three say what an expression target
means: its reach, its version rule, and that nothing is checked at publication.

**Why this priority**: the architect accepted the open target on the condition that the author is warned. The
capability works without it, but may not ship without it.

**Independent Test**: In Studio, open a `DispatchWorkflow`, switch the target to JavaScript, and verify the note and
the warning of FR-017 are shown. Publish and verify publication succeeds and reports the warning. Switch back to the
list and verify the warning is gone and the list behaves as before.

**Acceptance Scenarios**:

1. **Given** a literal target, **When** the author opens the step, **Then** the list of workflows is shown as today.
2. **Given** the author switches the target to an expression, **When** the field is shown, **Then** its description
   carries the note of FR-017.
3. **Given** a workflow with a computed target, **When** it is validated or published, **Then** warning
   `DispatchWorkflow/ComputedTarget` is reported for the node, and publication is not blocked.
4. **Given** a workflow authored by hand, never converted, **When** its target is an expression, **Then** scenarios 2
   and 3 hold: the warning does not depend on the Elsa 3 conversion.
5. **Given** a workflow with a computed target, **When** its published executable is inspected, **Then** the node is
   marked as having a target chosen at run time.

### Edge Cases

- **The expression gives a different id on every run.** Each run resolves its own.
- **The expression gives the parent's own id.** The parent starts itself. The nesting limit of 32 ends the chain with
  the existing fault (G8).
- **The target has more than one live published executable** (several slots). Not eligible, reason `ambiguous`, as
  publication refuses it for a literal target.
- **The target's executable has no current input contract** (published before spec 097). Not eligible, reason
  `republish-needed`.
- **The process stops between resolving and the checkpoint.** Nothing was committed. The step runs again and resolves
  again, possibly to a newer version.
- **The chosen executable's publication is replaced or retired before the child starts.** The child starts on the
  executable the step chose: the dispatch record authorizes it and keeps it (FR-007). No other version starts.
- **The chosen executable's publication is retired and collected between resolving and the checkpoint.** The window
  is the step's own run, before its record exists. Collection also needs the creation grace to have passed and a
  sweep to run in that window. If it happens, the child start finds no executable, delivery fails, and the dispatch
  ends as `DispatchFailed`. No other version starts.
- **A dispatch that ended as `DispatchFailed` is redriven by an operator.** Only a dispatch that does not wait can be
  redriven. The redrive makes the same record `Pending` again: it names the executable the step chose, so the child
  starts on that version, also when the workflow was published again meanwhile. While the record was ended it kept
  nothing; if the executable was collected in that time, the start fails again. No other version starts.
- **A host start-deny policy refuses the chosen executable.** As today: no child state, and the dispatch ends as
  `DispatchFailed`.
- **A literal target that is an empty string, or an unbound target.** Refused at publication as today.
- **A computed target inside a bulk dispatch's `Dispatch` slot.** Evaluated once per pass, so it may read
  `variables.currentItem`. Passes may resolve to different versions when the target is republished during the fan-out.
- **A test run of the parent.** The published target is chosen. The child runs inside the parent's test scope.
- **A release (spec 1225) that contains the parent.** It does not carry the workflows the expression can name. They
  must be part of the release by their own selection, or already serve in the destination.

## Requirements *(mandatory)*

### Functional Requirements

**The activity**

- **FR-001**: `DispatchWorkflow.WorkflowDefinitionId` MUST accept an expression. Publication MUST accept a parent
  whose target is an expression that can give text. A target that is unbound, or a literal that is blank or not text,
  MUST be refused at publication as today.
- **FR-002**: A literal target MUST keep its present behaviour: resolution and pin at publication, the publication
  checks of specs 096 and 097, the dependency, the behavioural hash and the stored form. The one exception is the
  set of publications that count, which FR-004 defines for both kinds of target. A parent with only literal targets
  whose workflows are published in the parent's tenant only MUST compile to the same executable hash as before this
  specification.
- **FR-003**: The kind of target is decided by the binding, not by a setting: a literal is pinned, anything else is
  computed. There MUST be no input, option or host setting that turns a literal into a run-time lookup or a computed
  target into a pin.
- **FR-004**: When a step with a computed target runs, it MUST evaluate the target once and resolve the result, trimmed
  of surrounding white space, with the check publication applies to a literal: the definition has exactly one live
  published executable the parent execution may start, and that executable carries the current input contract.
  A workflow of another tenant MUST never be eligible. The tenant rule is one rule for a literal and for a computed
  target: the publications that count are those of the parent's tenant and those that carry no tenant, which is the
  rule the runtime already applies when it starts a workflow in a named tenant. Publication of a literal target MUST
  apply it too. Before this specification a literal counted only publications of exactly the parent's tenant; the
  change admits a workflow published without a tenant, and makes a definition that has one executable published in
  the parent's tenant and another published without a tenant ambiguous for a literal as it is for a computed target
  (two publications of the same executable are not ambiguous). The lookup MUST ask the store for the
  publications of the one definition, not read every publication.
- **FR-005**: The executable chosen is the one published when the step runs. The step MUST NOT prefer a version
  published when the parent was published or when the parent run started.
- **FR-006**: The realized inputs MUST be validated against the chosen executable's declared inputs before the dispatch
  is committed, with the existing rules of spec 097 FR-005 and FR-006. Publication MUST NOT check the inputs of a node
  with a computed target against any workflow.
- **FR-007**: The checkpoint that commits the step MUST record the chosen executable's exact identity and its
  publication provenance in the dispatch record, together with the definition id the expression gave.
  - Delivery of the child start MUST use that recorded executable and MUST NOT resolve the definition again.
  - The committed record authorizes starting the exact executable it names, also after the target was republished
    or unpublished (ADR 0043, run-time dispatch amendment). The start needs no live publication. It is refused when
    no committed record names this child, this executable and this start context, when the record's target was not
    resolved at run time, or when the record has ended and no child exists. A start delivered again after the child
    ran starts nothing: it is answered from the child that exists. The host start-deny policy still applies. It MUST NOT start
    another version.
  - The record keeps that executable from collection while its status is `Pending` or `Started` (ADR 0040, third
    root set). Once the child exists, the child's own execution record keeps it.
  - Example: the step resolves `acme-handle-order` to version 3 and commits. Version 4 is published before the child
    start is delivered. The child starts on version 3. The next run of the step resolves version 4.
- **FR-008**: When the target is not eligible, the step MUST fault before any dispatch record, start intent, wait or
  child exists.
  - The fault carries code `dispatch.target-not-eligible` and one reason: `no-id` (an empty or blank text),
    `not-published` (no live published executable in the tenant, whatever the cause), `ambiguous` (more than one) or
    `republish-needed` (no current input contract).
  - The message names the id the expression gave, cut to 200 characters, and says what to do: publish the workflow,
    or correct the value the expression reads.
  - `not-published` MUST read the same whether the id is unknown, unpublished or published in another tenant.
  - No outcome is selected. The workflow's incident strategy applies.
  - The target stays a required text input. A null, and a value that is not text, are refused by the value model's
    own rule for such an input before the activity runs (`VF-ACT-004` for null, spec 1228), exactly as for any other
    required input. This spec adds no second rule for them. Where a workflow's null policy turns null into the empty
    text, the step sees an empty text and faults with `no-id`.
- **FR-009**: The outcome set, the outputs (`ChildWorkflowExecutionId`, `Status`, `Output`), the deterministic child
  id, the nesting limit, the lineage the child inherits and the cancellation rules MUST be the same for a computed
  target as for a literal one.
- **FR-010**: A node with a computed target MUST contribute no executable dependency. Its compiled node MUST carry a
  marker that its target is chosen at run time, so that Studio, executable inspection and release inspection can show
  it. The parent's behavioural hash covers the target expression as it covers any input binding.
- **FR-011**: Publication's exact-cycle check does not apply to a computed target. The run-time nesting limit (spec 097
  FR-022 to FR-026) MUST apply unchanged and is the bound on recursion through a computed target.
- **FR-012**: A secret reference on `WorkflowDefinitionId` MUST still be refused at publication with `VF-ACT-012`.
  The declared reason changes from "read at publication" to "stored by the activity", because the chosen id is kept
  in the dispatch record. An expression target that reads a secret is refused by the same rule.

**The awaited form, bulk dispatch and BPMN**

- **FR-013**: `WaitForCompletion` true with a computed target MUST behave as spec 1245 describes: the wait, the
  resume, `Output`, `Status` and the withheld-output warning are unchanged. A target that is not eligible faults the
  step at once (FR-008); the step does not wait.
- **FR-014**: A `DispatchWorkflow` in the `Dispatch` slot of `BulkDispatchWorkflows` MAY have a computed target. It
  is evaluated and resolved once per pass. A pass whose target is not eligible faults as spec 1242 describes for a
  fault of the `Dispatch` execution itself. No bulk dispatch service changes.
- **FR-015**: A `DispatchWorkflow` bound to a BPMN call activity MAY have a computed target, with the rules above.
  BPMN import MUST keep writing a literal id. BPMN export MUST write `elsa:workflowDefinitionId` only when the bound
  node's target is a literal.

**Studio**

- **FR-016**: The target MUST be authored through Studio's generic input editor, with no code specific to this
  activity: the list of workflows for a literal, and the ordinary expression editor when the author switches the
  input to an expression. The list and what it offers are unchanged.
- **FR-017**: Whenever `WorkflowDefinitionId` is an expression, Elsa 4 MUST warn the author. This is product
  behaviour, for a workflow authored by hand as much as for a converted one.
  - **Where.** A warning-level validation finding `DispatchWorkflow/ComputedTarget` on the node, raised by a draft
    validator of the `DispatchWorkflow` design module through the existing validation mechanism (the one that reports
    `ValueFlow/ConcurrentWrite`). It is therefore shown in Studio while the author composes the workflow and reported
    at publication. It never blocks saving or publishing. In addition the target field's description carries a note.
    The description is one text for the field, shown for a literal as well, so the note says which part applies to an
    expression.
  - **No acknowledgement.** The warning is shown; nothing is confirmed, and there is no setting to silence it.
  - **Text of the warning.** It MUST cover these three points in plain words, with the example:

    > Dispatch Workflow '{node}' chooses the workflow to start with an expression. Three things differ from picking a
    > workflow from the list.
    > (1) Reach. The expression can start any workflow published in this tenant. When its value comes from a request
    > or from data, whoever supplies that value chooses the workflow. Check the value first, for example against the
    > ids you expect.
    > (2) Version. The step starts the version that is published when the step runs. A workflow picked from the list
    > keeps the version that was published when this workflow was published. Example: 'acme-handle-order' is
    > republished; a step that picked it from the list keeps starting the earlier version until this workflow is
    > published again, and a step that gets 'acme-handle-order' from an expression starts the new version on its next
    > run.
    > (3) Nothing is checked at publication. Whether the workflow exists, and whether it declares the inputs this step
    > passes, is only known when the step runs. A value that names no published workflow faults the step.

  - **Text of the field note.** The same three points, shortened: "Pick a workflow from the list, or give its
    definition id with an expression. With an expression: the workflow is chosen when this step runs. It can be any
    workflow published in this tenant, so check a value that comes from a request or from data. The version published
    at that moment runs; a workflow picked from the list keeps the version pinned when this workflow was published.
    Nothing is checked at publication: a value that names no published workflow faults the step."
  - The inspection of a published executable MUST show the marker of FR-010 on the node.

**The Elsa 3 conversion**

- **FR-018**: An Elsa 3 `ExecuteWorkflow` or `DispatchWorkflow` whose `workflowDefinitionId` is an expression MUST
  convert to one `DispatchWorkflow` with that expression as its target, rewritten by the ordinary expression rules.
  The Elsa 4 input is text, so the expression must give text when the step runs (FR-008). Every other member converts
  as specs 236, 1245 and #5808 describe. The refusal `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT` for a computed
  `workflowDefinitionId` on these two activities, and its Switch guidance, are removed. An expression with no text
  stays refused (FR-022).
- **FR-019**: Each such node MUST raise warning `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`, with a code-table entry.
  It repeats the three points of FR-017 (reach, version, nothing checked at publication) for the migration engineer,
  and is never the only place they appear: the converted workflow raises `DispatchWorkflow/ComputedTarget` in Elsa 4
  like any other. It says, in this order:
  - that the workflow is chosen when the step runs, as in Elsa 3, and that the version published at that moment runs,
    where a literal id keeps the version pinned when the parent was published;
  - that the expression can start any workflow published in the tenant, as in Elsa 3, so a value taken from a request
    or from data lets the caller choose;
  - that the conversion could not check the workflow or its inputs, because it cannot know which workflow the
    expression gives;
  - what to check: every workflow the expression can name is published in the Elsa 4 host under the same id; each
    declares every input this step passes, spelled exactly as declared (Elsa 3 ignored an undeclared name and matched
    names in any letter case; Elsa 4 faults the step);
  - that a value naming no published workflow faults the step, as in Elsa 3.

  The warning MUST NOT quote the expression (reports carry no input text).
- **FR-020**: The migration report's list of workflows that are started but not in the export (spec 1237 FR-018
  item 5) cannot include a computed target. The report MUST instead list each definition that has a computed target
  under the same heading, with the node's id and the sentence "starts a workflow chosen at run time; the export
  cannot show which". An input map on such a node is carried unchecked: the #5808 check needs a target of the same
  import, and the existing `ELS3-BEHAVIOUR-DISPATCH-INPUT-NAMES` warning applies to a map built by an expression.
- **FR-021**: An Elsa 3 `BulkDispatchWorkflows` whose `workflowDefinitionId` is an expression MUST convert. The
  refusal `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT` for that member is removed.

  The problem: Elsa 3 handed every child all of an item's members, and the child took the ones it declares, in any
  letter case, and ignored the rest. Elsa 4 accepts only declared names, spelled as declared (#5808). For a literal
  target the conversion writes that matching out, because it can read the target's declared inputs (spec 1242
  FR-016). For a computed target it cannot: the workflow is only known when the step runs, and an input expression
  cannot read a workflow's declared inputs. Example: items `{ "orderId": 7, "note": "x" }`, target
  `getAcmeSettings().handlerId`, and the chosen workflow declares `OrderId` only.

  What is converted:
  - The `Dispatch` node carries the target expression, the wait, the correlation function and the cancellation
    literal as for a literal target.
  - Its per-item `Inputs` expression is built from the item alone, when the pass runs: the static `Input` entries;
    then every member of a map item under its own name, or any other item under `DefaultItemInputKey`. The item wins
    a clash. No name is filtered, matched or respelled.
  - The rules of spec 1242 for `Items`, `DefaultItemInputKey`, a static `Input`, the wait, the branches and the
    removed members apply unchanged. A static `Input` map is carried unchecked. An `Input` in an expression language
    stays refused as today.

  What differs from a literal target, each reported in warning `ELS3-BEHAVIOUR-BULK-DISPATCH-TARGET-COMPUTED`:
  1. A member the chosen workflow does not declare faults that item's pass. Elsa 3 ignored it; with a literal target
     the conversion drops it. In the example, `note` faults the pass.
  2. A member spelled in another letter case than the declared input faults that item's pass. Elsa 3 matched it; with
     a literal target the conversion respells it. In the example, `orderId` faults the pass.
  3. An item that is not a map is always passed under the item key. When the chosen workflow does not declare that
     key the pass faults. Elsa 3 ignored it; with a literal target the conversion passes nothing.
  4. The target expression is evaluated for each item. Elsa 3 evaluated it once for the activity. The items of one
     activity can start different workflows, or different versions, when the value or the publication changes during
     the fan-out.

  The warning MUST say plainly that the workflow publishes, and that every item carrying a member the chosen
  workflow does not declare, or a member spelled in another letter case, will fault its dispatch until the `Items`
  expression is changed (architect's decision of 2026-12-07: stay strict, as #5808 does; no fitting at run time).

  The faults of 1 to 3 are the existing fault of the `Dispatch` execution (spec 1242), so they are loud, per item, and
  handled as that spec describes. The warning's guidance gives the change that makes the conversion exact, in Elsa 3
  and before converting: make the `Items` expression give objects that carry exactly the inputs the workflows
  declare, spelled as declared. Before: Items `return getAcmeOrders();`. After: Items
  `return getAcmeOrders().map(order => ({ OrderId: order.orderId }));`. It also says to check that every workflow the
  expression can name declares the same inputs. The node also raises the warnings of FR-019 and of spec 1242.

  Considered and rejected: fitting the item to the chosen workflow's declared inputs when the pass runs. It needs a
  function that reads a workflow's declared inputs from inside an input expression. A registered function gets JSON
  arguments and no tenant or execution context (spec 1223), the lookup would resolve the target a second time, apart
  from the step's own resolution, and it would make Elsa 3's loose matching a lasting part of Elsa 4 for one case.

  Nothing in this case is refused that converts for a literal target.
- **FR-022**: What still does not convert, each with its existing code and guidance: a target that is null or absent
  (required); a target expression with no text, which names no workflow (`ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`); a
  target expression in a language the converter refuses; a target expression that calls a host function
  Elsa 4 does not have (`ELS3-JS-HOST-FUNCTION-MISSING`, with the function-library and registration routes of
  spec 1252).
- **FR-023**: The converter's mapping documentation (`extensions/Elsa3/src/Mapping/README.md`), the activity's README
  and the `DispatchWorkflow` extension-point catalog MUST describe the two kinds of target and the version rule of
  each. The adjusted acceptance fixture of spec 1245 (a literal id in place of the script, approved on 2026-11-26)
  MUST get its original target script back, and its assertions MUST pass. Its other adjustments belong to other
  specs and stay.

### Key Entities

- **Literal target**: a `WorkflowDefinitionId` given as a literal. Resolved and pinned when the parent is published.
- **Computed target**: a `WorkflowDefinitionId` given by an expression. Resolved when the step runs.
- **Eligible workflow**: a definition with exactly one live published executable the parent execution may start
  (published in its tenant or without a tenant), carrying the current input contract. Publication applies the same
  check, with the same tenant rule, to a literal (FR-004).
- **Dispatch record**: the existing durable record of one dispatch. For a computed target it is also what names the
  chosen executable, authorizes its start and keeps it available until the dispatch ends.

## Recorded decisions

No accepted decision is reversed. Two are extended, and the extension needs the architects:

- **ADR 0043 (publication slots define start authority).** Today a child that is no longer published can be started
  only through its parent's dependency edge. A computed target has no edge. The proposal: a committed dispatch record
  whose target was resolved at run time is retained start authority for the exact executable it names. This is the
  rule the amendment of 2026-11-06 gave to accepted trigger work, applied to a dispatch.
- **ADR 0040 (one artifact store with reference-derived lifetime).** Today an executable is kept by a live source
  reference or by a retained execution record, and their dependency closures. Between the step's commit and the
  child's start, an executable chosen at run time is in neither set once its publication is retired. The proposal: a
  dispatch record that has not reached a terminal status is a third root for the executable it names.

The amendment text is in both ADRs. The architect approved it on the pull request of this spec on 2026-12-08
([approval](https://github.com/elsa-workflows/elsa-foundation/pull/6637#issuecomment-7512343155)), before the merge. The reasoning is in
[adr-proposal.md](adr-proposal.md). FR-007 is built on it.

Specs 096 and 097 are not ADRs. This specification supersedes one statement in each for a computed target only:
096 FR-007 ("MUST execute the pinned artifact rather than resolving the definition's current publication again") and
the `DispatchPinSource` rule that the id must be a literal. For both kinds of target it supersedes spec 097 FR-001
and its research decision 12 in one point: a workflow published without a tenant counts beside those of the parent's
tenant (FR-004). Spec 1245's out-of-scope note on a dynamic child and
spec 1242 FR-003's "a literal pinned at publish" for the node in the `Dispatch` slot are superseded in the same way,
as is the literal-only rule for `WorkflowDefinitionId` in spec 1242 FR-012 (FR-021).

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A parent with a computed target publishes in a host with no other published workflow, and its
  executable lists zero dependencies for that node.
- **SC-002**: For every parent with only literal targets in the existing test corpus, the executable hash before and
  after this change is identical.
- **SC-003**: In the republish tests, the child runs the version published when the step ran in every case. A
  dispatch committed before a republish or unpublish starts the version it chose and never another.
- **SC-004**: Each of the not-eligible cases (unknown id, unpublished, other tenant, blank, several live executables,
  no input contract) produces one fault with the documented code and reason, and zero dispatch records and zero
  children. A null and a value that is not text are refused by the platform's input rule, also with zero dispatch
  records and zero children.
- **SC-005**: Redelivering the step's checkpoint and the child start at least twice yields one child, on the recorded
  version.
- **SC-006**: The Elsa 3 definition of the Problem section converts with one dispatch node, one
  `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED` warning and no refusal, publishes with no target present, and starts the
  workflow its setting names once that workflow is published.
- **SC-007**: Every definition of the finish-line migration set whose only blocker is a computed target on an Execute
  Workflow or Dispatch Workflow converts without a change to the Elsa 3 definition.
- **SC-008**: A workflow authored in Elsa 4 with an expression target reports `DispatchWorkflow/ComputedTarget` at
  validation and at publication, publishes, and reports nothing once the target is a literal again.
- **SC-009**: An Elsa 3 Bulk Dispatch Workflows with a computed target converts and publishes; a pass whose item
  carries exactly the declared inputs starts its child, and a pass whose item carries an undeclared member faults.
- **SC-010**: The awaited acceptance fixture of spec 1245 passes with the original script as its target.

## Assumptions

- Access to a workflow is its tenant, as spec 097 decided (research decision 12), with a workflow published without
  a tenant open to every tenant (FR-004). Finer author or role rules do not
  exist for a literal target either. When they arrive they must cover a computed target at run time.
- A workflow chosen by a setting is published under the same definition id in Elsa 4 as the id the setting holds.
  The conversion keeps definition ids, so this holds for workflows that come from the same Elsa 3 host.
- The generic input editor already lets an author switch a list input to an expression; this specification adds no
  editor. FR-017's text is carried by the input's description metadata.
- Release promotion (spec 1225) shows the marker of FR-010 through its existing node inspection. Carrying the possible
  targets in a release is out of scope: the release cannot know them.

## Out of Scope

- A declared candidate set, and any list that limits which workflows an expression may choose (Design, option A and C).
- A host setting that turns computed targets off.
- Fitting a bulk dispatch item to the chosen workflow's declared inputs at run time (FR-021, considered and
  rejected).
- An acknowledgement or a setting that silences the warning of FR-017.
- Choosing a version, a slot or another tenant through the expression. The expression gives a definition id only.
- Any change to a literal target other than the tenant rule of FR-004.
- The list Studio offers for a literal target (G17). It stays as it is: every definition with exactly one live
  publication.
