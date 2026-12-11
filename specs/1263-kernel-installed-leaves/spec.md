# Feature Specification: Installed activities with a credential input, and installed activities that run in the background, on the kernel host

**Feature Branch**: `agent/claude/1263-kernel-installed-leaves`

**Created**: 2026-12-11

**Status**: Implemented — 2026-12-11, [#6870](https://github.com/elsa-workflows/elsa-foundation/pull/6870)

**Input**: #6396 (installed .NET activities on the kernel host), the parts left after #6861 (connection inputs). These are
the acceptance lines of ADR 0101 slice 3 (#6779) for activities a host or module installs: "a third-party leaf with a
credential input and one with background placement and a timeout outcome run". The rest of slice 3 (the engine creating
registered leaves itself, the eight built-in leaves merged into their module classes, `HostedActivity` and
`InstalledActivities` deleted) is not in this spec. Child activities are spec 1265; waiting activities are slice 6.

**A stop-gap on the bridge.** Like #6861 (connection inputs), this runs the two capabilities on today's installed-activity
bridge (`HostedActivity`, `InstalledActivities`), which ADR 0101 slice 3 deletes. It adds no public type to the Native
authoring surface and no twin. What slice 3 keeps is the behaviour and its tests: a secret stays a reference everywhere
the run keeps anything and is resolved at each activation under the run's tenant; background placement is a declared
trait on the activity's registration. Slice 3 moves both into the engine's own leaf creation and ports these tests.

## Problem

A module ships a .NET activity "Look up policy" that calls a partner API with an API key. The key is declared as a
credential input, so publication accepts only a secret reference for it: an author binds it to the secret
`partner-api-key`. On the default (kernel) host:

| What the author does | What happens today |
|---|---|
| Publishes a workflow with "Look up policy", its API key bound to `partner-api-key` | refused: "Look up policy has a credential input, which this host does not run for installed activities yet" |
| Same, with the credential input left unbound | refused the same way |
| Any activity with any input bound to a secret | refused: "Secrets are outside release 1 on this host" |

A second module ships "Score claim", which calls a slow scoring service. It should run outside the run's own turn, like
Send HTTP Request, so that two branches of a Parallel call the service at the same time and a slow call does not hold
the run. The activity's class says so (`[Background]`), or the author places the node in the background. On the
kernel host the node is refused: "This node runs in the background, which this host does not run for installed
activities yet."

The best-practices guide (PR #6805) tells organisations to build exactly these activities: credential inputs for keys
that have no connection (`payloads.md`), and activities that run their work outside the run's turn (`parallel-work.md`).
Both carry "Not yet run by the default host".

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Run an installed activity with a credential input (Priority: P1)

A module's activity declares a credential input. An author binds it to a secret of the host and publishes. When the
step runs, the activity receives the secret's current value in that input and calls the partner with it.

**Why this priority**: it is the capability the guide's payloads page rests on.

**Independent Test**: publish a workflow with an installed activity whose credential input is bound to a secret the
host holds; run it; the activity sees the secret's value; nothing the run stores holds the value.

**Acceptance Scenarios**:

1. **Given** a host whose secret store holds `partner-api-key`, **When** a run reaches an installed activity whose
   credential input is bound to it, **Then** the activity runs with the secret's value in that input.
2. **Given** the secret was changed since the workflow was published, **When** a later run (or a later activation of
   the same step) reaches the activity, **Then** it gets the new value, with no republish.
3. **Given** the activity fails with a message that contains the secret's value, **When** the fault is recorded,
   **Then** the recorded message shows the value masked.
4. **Given** the credential input is left unbound, **When** the step runs, **Then** the activity runs with no value in
   it, as for any unbound input.
5. **Given** the secret does not exist, or the host composes no secret store, **When** the step runs, **Then** it faults
   with a stable code and a message that names the input and the reason code, and carries no value.
6. **Given** a run admitted under a tenant other than the shell's (and not the shell's own Test Run namespace), **When**
   it reaches the activity, **Then** the secret is not resolved and the step faults with a stable code.
7. **Given** a secret bound to any input that is not a credential input of an installed activity, **When** the
   workflow is published, **Then** it is refused as today.

---

### User Story 2 - Run an installed activity in the background (Priority: P1)

A module's activity runs as background work: its class declares background placement, or the node is placed in the
background by the author (publication already checks that the activity allows it). The step runs outside the run's
turn, and the run continues with its result when it is done.

**Why this priority**: it is the capability the guide's parallel-work page rests on.

**Independent Test**: publish a workflow whose installed activity declares background placement; run it; the
activity runs as a background job and the step completes with its result and outcome.

**Acceptance Scenarios**:

1. **Given** an installed activity whose class declares background placement, **When** a run reaches it, **Then** it
   runs as background work after the turn that reached it is committed, and the step completes with the activity's
   result and outcome.
2. **Given** an installed activity whose node the author placed in the background, **When** a run reaches it, **Then**
   it runs as background work the same way.
3. **Given** the class declares a timeout input, a default timeout and a timeout outcome, **When** the work does not
   end before the deadline, **Then** the step completes on the timeout outcome; without a timeout outcome it faults.
4. **Given** the timeout input is bound, **When** the step runs, **Then** its value sets the deadline, read by the same
   rule as Send HTTP Request's timeout.
5. **Given** a background activity with a credential input bound to a secret, **When** the work runs, **Then** the
   secret is resolved inside the work, and the work's stored arguments hold the reference only.
6. **Given** a background activity with a connection input, **When** the work runs for a run of the shell's tenant,
   **Then** the connection is applied; for any other tenant it is not, as for an inline run (spec 1260/1261).
7. **Given** the activity faults inside the work with a message holding a revealed secret, **When** the fault is
   recorded, **Then** it is masked.

### Edge Cases

- A credential input bound to an expression, a variable or a literal is refused at publication already
  (credential-literal rule); the kernel adds nothing for it.
- Two credential inputs on one activity, bound to two secrets: both are resolved, both are masked.
- A resolution that fails as retryable (store unavailable) faults the step like any other activity fault; the author
  retries it as any faulted step.
- A background installed activity in a Test Run: the work runs under the Test Run namespace and gets the shell
  tenant's secrets and connections, as an inline step does (spec 1261).
- A background installed activity whose host composes no installed-activity runner faults with the existing
  `hosted.unavailable` code.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The kernel host MUST publish and run an installed activity that declares a credential input. The
  credential-input refusal at publication, in the toolbox and at run time is removed.
- **FR-002**: A secret reference bound to a credential input of an installed activity MUST travel through the
  published workflow, the run's state, its retry material and any background work's arguments as the reference only.
  The run never stores a secret value of its own accord; a value the activity itself returns as its result or
  output is the activity's to keep out, as it is for a built-in activity.
- **FR-003**: The host MUST resolve each such reference when the activity is activated, each time it is activated,
  through the host's one secret resolver, under the tenant the host applies its own connections to for that run (the
  shell's tenant for a run of that tenant or the shell's Test Run namespace, spec 1261), and set the value on the input
  before the activity runs.
- **FR-004**: Each resolved value MUST be registered with the host's secret mask for that activation, so the fault
  message the host records is masked, and MUST be released when the activation ends.
- **FR-005**: A reference the host cannot resolve MUST fault the step before the activity runs, with one of three
  stable codes: no secret resolver or no secret mask composed (`hosted.secret-unavailable`); the run's tenant gets no
  secrets of this shell (`hosted.secret-not-admitted`); the resolver failed (`hosted.secret-unresolved`, the message
  names the input and the resolver's failure code). A secret for an input that is no credential input of the activity
  faults `hosted.input-unknown`, and a value the input's type cannot hold faults `hosted.input-invalid`. No message
  carries a value or the store's error text.
- **FR-006**: A secret bound to anything other than a credential input of an installed activity MUST stay refused at
  mapping, with today's message.
- **FR-007**: The kernel host MUST run an installed activity as background work when its class declares background
  placement (ADR 0101's `[Background]`: timeout input, default timeout, timeout outcome) or its node's placement is
  Background. The background-placement refusal is removed.
- **FR-008**: Background work for an installed activity MUST run the activity through the same installed-activity
  runner as an inline step: the same input reading, result checks (declared outcomes, required result), connection
  admission and masking, under the tenant of the work. The job reads nulls by the workflow's DefaultOnNull and
  undefined-as-null settings; it has no step to record a null-default warning on, so that warning is not recorded.
- **FR-009**: The deadline MUST come from the declared timeout input when bound and valid, else the declared default
  (also when the activity declares no timeout input); when it passes, the step completes on the declared timeout outcome, or faults without one. A node placed in the
  background whose class declares no placement has no deadline.
- **FR-010**: A toolbox entry for an installed activity with a credential input or a background declaration MUST no
  longer be shown as unavailable for that reason.

### Key Entities

- **Credential input**: an input of an installed activity that holds a key; bound only to a secret reference.
- **Secret reference**: the name (with optional type and scope) of a stored secret; never its value.
- **Background placement**: the declaration that an activity runs as background work, with its timeout rule.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A workflow with an installed activity whose credential input is bound to a secret publishes and runs on
  the default host, and the activity receives the secret's current value (unit test).
- **SC-002**: In every stored form of the run (state, retry material, background arguments) the secret's value occurs
  zero times (unit test).
- **SC-003**: A fault whose message carries the resolved value is recorded with the value masked, inline and in the
  background (unit tests).
- **SC-004**: An installed activity with background placement and a timeout outcome runs as background work and
  completes on the timeout outcome when its deadline passes (unit test).
- **SC-005**: The two refusals ("has a credential input", "runs in the background … for installed activities") no longer
  occur anywhere in the kernel host; the "waits" and "child activities" refusals still do.

## Assumptions

- The secret resolver and secret mask contracts the old core used (`IRuntimeSecretResolver`, `IRuntimeSecretMask`)
  are the host's; the Secrets module's bridge implements the resolver. A host without one gets the FR-005 fault.
- Secrets follow the same tenant rule as connections: a shell resolves only its own tenant's secrets, for runs of that
  tenant and its own Test Run namespace.
- A retryable resolution failure is a fault like any other; the kernel does not park an activity for it.
- Old-contract installed activities (`Elsa.Activities.Runtime.Core`) are the installed activities hosts ship today; this
  spec runs them. Running new-contract registrations from the engine itself is the rest of ADR 0101 slice 3.
- The background-placement declaration is read from the activity's registration (its descriptor), as ADR 0101 puts the
  trait there. Every kernel host path maps through the activity registry; a mapping without one (tests, tools) sees
  only the node's own placement.
- An installed activity declares the trait with ADR 0101's `[Background]` from the contract package
  (`Elsa.Activities`), which slice 3 keeps; `[BackgroundExecutionSafe]` keeps its publication meaning (the node may be
  placed in the background).
