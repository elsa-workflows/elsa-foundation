# Keep a process alive for days or months

## Problem

An application for a policy with a medical assessment takes six weeks: questions go to the applicant, a report comes back from a doctor, an underwriter decides. In those six weeks the servers are restarted several times, a new version of the process is published twice, and the calculation service gets a new address.

A run that lives that long meets things a short run never sees. It must survive restarts. It can wait for an answer that never comes. What it read on the first day can be out of date on the last. It runs on a version of the process that is no longer the newest. And when it stops, someone must be able to see why and what to do.

## What you get without doing anything

- A run is saved at every wait, fault and completion. A waiting run survives a restart and can continue on another host.
- A run keeps the published version of the workflow it started with, and the versions of its reusable activities.
- When you choose nothing, the [persistence mode](../glossary.md#persistence-mode) is the host's default, or **Balanced** when the host has none.
- Every run shows its **Timeline** and its **Issues**: the steps that were saved, the incidents, a suggested next step and the recovery actions the host offers.
- A run that the host cannot safely deliver to is parked and kept until an operator acts.

Not done for you: a wait without a deadline stays open for ever, values read before a wait are not refreshed, and a reservation taken before a wait is not released.

## Practice

**Let the run do nothing but wait between its steps, keep in it only what it needs to continue, and hold nothing across a wait.**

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

The persistence mode decides how often the run's state is saved, or committed, while it does work:

| Persistence mode | Saves the run's state | Choose it for |
|---|---|---|
| **Durable** | After every activity | A process with people in it, and a process where a step must never run twice after a crash |
| **Balanced** | At every wait, fault and completion, and after a number of activities. After a crash the activities since the last save run again | A process whose steps are all safe to repeat |
| **Ephemeral** | At every wait, fault and completion only | Short runs whose history is not needed. Not for a process that waits |

## Why

- **Each wait is a point where the run is saved and nothing runs.** A restart or a deployment between two steps does not touch it.
- **Everything a run holds is saved with it, at every save.** A run that holds documents grows with every step and keeps data longer than needed.
- **The world moves while the run waits.** An address, a price or a status can be different six weeks later.
- **A reservation held across a wait blocks others for as long as the wait lasts.** That can be weeks.
- **In six weeks a system will be down at least once.** A second run for the same case repeats work that the first already did.

## Rules

1. **The run holds references, not content.** For example, the application number, not the application. See [Handle large or sensitive values](payloads.md).
2. **Every wait has a deadline.** See [Act when something takes too long](deadlines.md).
3. **Nothing is held across a wait**: no reservation, no token, no open result of another system that can change. See [Protect an entity from concurrent change](protect-an-entity.md).
4. **Read again after every wait what may have changed.** Read it from the owning system with the reference you kept.
5. **A run keeps the version it started with.** Publishing a new version changes new runs only. Decide before each change what happens to the runs in flight. See [Change a process that has runs in flight](change-a-running-process.md).
6. **A fault in a long run goes to operations, not to a second run.** The run keeps its history and its incident, and operations decides how it goes on. See [Operate and recover runs](operate-and-recover.md).

## In the workflow

1. Draw every point where the process depends on someone else as a wait: an event, a call-back, a task for a person, a Delay. See [Wait for something outside the workflow](wait-for-an-event.md) and [Hand a case to a person and continue](people-in-the-process.md).
2. Open the workflow's **Properties** and choose the **Persistence mode**: **Durable**, **Balanced** or **Ephemeral**, as in the table above. A wait, a fault and a completion are saved in every mode, so a waiting run survives a restart in each of them. The mode is part of the published version, and a run keeps the mode it started with.
3. After every wait, read again what may have changed. Read it from the owning system with the reference you kept; do not trust a copy from before the wait.
4. Keep variables few and small. The run's state is written at every save.
5. Give every wait a deadline path. A run without one can stay open for ever.
6. Release what you hold before a wait and take it again after. Finish the reserved part, release, wait, reserve again.
7. Put the reason for the chosen persistence mode in the workflow's description.

**When a run stops on a fault:** do not start a second run for the same case on your own. The first run has already done part of the work. Operations opens the run's [incidents](../glossary.md#incident), reads the suggested next step and uses the recovery actions of the host. See [Operate and recover runs](operate-and-recover.md) and [Tell failure from rejection](fail-and-reject.md).

**When the process changes** while runs are open, see [Change a process that has runs in flight](change-a-running-process.md).

## Building blocks

Nothing is needed to keep a run alive. These keep it healthy:

| Building block | Kind | You need it when |
|---|---|---|
| Activities that stay compatible within a major version: no removed input, no changed meaning | Activity | Old runs fault after a release with "unknown input" or "unknown activity". See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md) |
| Activities that pass the [operation key](../glossary.md#operation-key) to the other system on every write | Connector activity | A letter is sent twice after a crash. See [Survive a repeated request](repeat-safely.md) |
| A host default for the persistence mode that fits the organisation | Host setting | Workflows whose workflow engineer chose nothing get a mode that does not fit them |
| A view or report of open runs by age and by step | Report | Nobody can say how many runs are open, or how old the oldest is |
| A store for large content, with activities that take and return references | Connector activity | A run's state grows with every step. See [Handle large or sensitive values](payloads.md) |

## Elsa 4 capabilities used

- **Durable runs**: a run is saved at every wait and continues after a restart or on another host.
- **Persistence modes**: Durable, Balanced and Ephemeral, as a host default and per workflow.
- **Pinned versions**: a run keeps the published version it started with; a published workflow keeps the versions of its reusable activities.
- **[Delay](../reference/activities/scheduling/delay.md)**, **Event**, **HTTP Endpoint** and user tasks as waits.
- **Timeline and Issues on a run**: the saved steps of a run, its incidents, the suggested next step and the recovery actions the host offers. See [Operate and recover runs](operate-and-recover.md).
- **Park and recovery**: when the host cannot safely complete a delivery to a run, it keeps the run and the delivery, reports the run as parked, and an operator restores or retries it.

## Checks

- [ ] Every wait has a deadline path.
- [ ] The persistence mode is not Ephemeral.
- [ ] The workflow's description says why the persistence mode was chosen.
- [ ] No variable holds a document, a file or a complete record of another system.
- [ ] Values that can change are read again after every wait.
- [ ] Nothing is reserved while the run waits.
- [ ] No run is older than the longest duration the workflow's deadlines allow.
- [ ] No second run was started for a case whose first run stopped on a fault.
- [ ] For every change of the process, the release note says what happens to runs in flight.
