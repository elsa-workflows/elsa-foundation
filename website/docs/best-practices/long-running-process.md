# Keep a process alive for days or months

## Problem

An application for a policy with a medical assessment takes six weeks. Questions go to the applicant, a doctor sends a report, and an underwriter decides. In those six weeks, the operator restarts the servers several times. The workflow engineer publishes a new version of the workflow twice. The calculation service gets a new address.

A run that lives that long meets problems that a short run never sees. It must survive restarts. It can wait for an answer that never comes. A value that it read on the first day can be out of date on the last day. It runs on a version of the workflow that is no longer the newest. When it stops, a person must see why, and what to do.

## What Elsa 4 does for you

- The host saves a run at every long wait, fault and completion. A run that waits survives a restart and can continue on another host.
- A run keeps the published version of the workflow it started with, and the versions of its reusable activities.
- If you choose nothing, the [persistence mode](../glossary.md#persistence-mode) is the default of the host. If the host has no default, it is **Balanced**. The host uses the mode of the workflow for every kind of start. A standalone trigger does not start an Ephemeral workflow. You cannot publish an Ephemeral workflow that starts on a Timer, a Cron or an Event. A dispatch to an Ephemeral workflow faults the step.
- Every run shows its **Timeline**: the saved steps, with the incident on the step that faulted.
- Sometimes the host cannot safely deliver to a run. Then the host parks the run and keeps it until an operator acts.

Elsa 4 does not do this for you:

- A wait without a deadline stays open for ever.
- The host does not read again the values that a step read before a wait.
- The host does not release a reservation that a step took before a wait.

## Practice

**Between its steps, let the run only wait. Keep in the run only what it needs to continue. Hold nothing across a wait.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive application] --> B[Ask applicant for medical details]
    B --> C[Wait: details received]
    C --> D[Request doctor's report]
    D --> E[Wait: report received]
    E --> F[Underwriter decides]
    F -->|Accepted| G[Issue policy]
    F -->|Rejected| H[Inform applicant]
```

The persistence mode decides how frequently the host saves, or commits, the data of the run while the run does work:

| Persistence mode | Saves the data of the run | Choose it for |
|---|---|---|
| **Durable** | After every activity | A process with people in it, and a process in which a repeat after a crash must be as rare as possible. A step that writes still needs an operation key |
| **Balanced** | At every wait, fault and completion, and after a number of activities. After a crash, the activities since the last save run again | A process in which it is safe to repeat each step |
| **Ephemeral** | At a fault and at a long wait. Also from the moment that the run starts background work or a child run, or uses an event. A run that completes in memory leaves no record. A short wait stays in memory for up to 5 seconds | Short runs that need no history. Not for a process that waits. In this mode, a **Create User Task** step faults, the host refuses an Event, Timer or Cron start, and a standalone trigger does not start the workflow |

## Why

- **At each wait, the host saves the run and nothing runs.** A restart or a new release of the host between two steps does not change the run.
- **At every save, the host saves all that a run holds.** A run that holds documents grows with every step. It keeps data longer than necessary.
- **The world changes while the run waits.** An address, a price or a status can be different six weeks later.
- **A reservation across a wait blocks others for as long as the wait continues.** That can be weeks.
- **In six weeks, a system is unavailable at least once.** A second run for the same case repeats work that the first run did.

## Rules

1. **The run holds references, not content.** For example, the application number, not the application. See [Keep large and sensitive values safe](payloads.md).
2. **Every wait has a deadline.** See [Act when something takes too long](deadlines.md).
3. **The run holds nothing across a wait**: no reservation, no token, no open result of another system that can change. See [Protect an entity from concurrent change](protect-an-entity.md).
4. **After every wait, read again the values that can have changed.** Read them from the owning system with the reference that you kept.
5. **A run keeps the version that it started with.** A new published version changes only new runs. Before each change, decide what happens to the runs in flight. See [Change a process that has runs in flight](change-a-running-process.md).
6. **A fault in a long run goes to the operator, not to a second run.** The run keeps its history and its incident. The operator decides if the run can continue or the case starts again. See [Operate and recover runs](operate-and-recover.md).

## In the workflow

1. Draw each point where the process depends on another party as a wait. Use an event, a call-back, a task for a person or a Delay. See [Wait for something outside the workflow](wait-for-an-event.md) and [Hand a case to a person and continue](people-in-the-process.md).
2. Open the **Properties** of the workflow. Choose the **Persistence mode**: **Durable**, **Balanced** or **Ephemeral**, as in the table above. In every mode, the host saves a fault and a long wait. In Ephemeral, a run that completes in memory leaves no record. A short wait stays in memory for up to 5 seconds, a **Create User Task** step faults, the host refuses an Event, Timer or Cron start, and a standalone trigger does not start the workflow. The mode is part of the published version. A run keeps the mode that it started with.
3. After every wait, read again the values that can have changed. Read them from the owning system with the reference that you kept. Do not trust a copy from before the wait.
4. Keep the variables few and small. The host writes the data of the run at every save.
5. Give every wait a deadline path. A run without one can stay open for ever.
6. Before a wait, release what you hold. After the wait, take it again. The order is: finish the reserved part, release, wait, reserve again.
7. Put the reason for the chosen persistence mode in the description of the workflow.

**When a run stops on a fault:** do not start a second run for the same case yourself. The first run did part of the work already. The operator opens the [incidents](../glossary.md#incident) of the run. The operator reads the suggested next step and uses the recovery actions of the host. If the run has ended, the operator checks what it did and starts the case again. See [Operate and recover runs](operate-and-recover.md) and [Tell failure from rejection](fail-and-reject.md).

**When the process changes** while runs are open, see [Change a process that has runs in flight](change-a-running-process.md).

## Building blocks

A run needs no building block to stay alive. These building blocks keep it healthy:

| Building block | Kind | You need it when |
|---|---|---|
| Activities that stay compatible within a major version: no removed input, no changed meaning | Activity | After a release, old runs fault with "unknown input" or "unknown activity". See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md) |
| Activities that pass the [operation key](../glossary.md#operation-key) to the other system on every write | Connector activity | After a crash, the step sends a letter twice. See [Survive a repeated request](repeat-safely.md) |
| A host default for the persistence mode that fits the organisation | Host setting | Workflows whose workflow engineer chose nothing get a mode that does not fit them |
| A view or report of open runs by age and by step | Report | Nobody can say how many runs are open, or how old the oldest is |
| A store for large content, with activities that take and return references | Connector activity | The data of a run grows with every step. See [Keep large and sensitive values safe](payloads.md) |

## Elsa 4 capabilities used

- **Durable runs**: the host saves a run at every wait, fault and completion. In Durable mode it also saves after every activity. The run continues after a restart or on another host.
- **Persistence modes**: Durable, Balanced and Ephemeral, as a default of the host and for each workflow.
- **Persistence mode for every kind of start**: the mode of the workflow applies, whatever starts the run. See [Persistence modes](../essentials/persistence-modes.md).
- **Pinned versions**: a run keeps the published version that it started with. A published workflow keeps the versions of its reusable activities.
- **[Delay](../reference/activities/scheduling/delay.md)**, **[Event](../reference/activities/primitives/event.md)**, **[HTTP Endpoint](../reference/activities/http/http-endpoint.md)** and user tasks: waits.
- **Timeline of a run**: the saved steps of a run, with the incident on the step that faulted. See [Operate and recover runs](operate-and-recover.md).
- **Issues tab**: the incidents of a run in one list, with a suggested next step and the actions that the host offers.
- **Park and recovery**: if the host cannot safely complete a delivery to a run, it parks the run. It keeps the run and the delivery until an operator recovers it.

## Checks

- [ ] Every wait has a deadline path.
- [ ] The persistence mode is not Ephemeral.
- [ ] The description of the workflow gives the reason for the persistence mode.
- [ ] No variable holds a document, a file or a complete record of another system.
- [ ] After every wait, the workflow reads again the values that can change.
- [ ] The run holds no reservation while it waits.
- [ ] No run is older than the longest duration that the deadlines of the workflow allow.
- [ ] Only the operator started a new run for a case whose first run stopped on a fault, after the repair.
- [ ] For every change of the process, the release note says what happens to runs in flight.
