---
id: long-running-process
title: Keep a process alive for days or months
principles: [diagram-is-the-procedure, pass-data-narrowly]
capabilities: [durable-runs, persistence-modes, pinned-versions, delay, incidents, run-history]
evidence: none
---

# Keep a process alive for days or months

## Problem

An application for a policy with a medical assessment takes six weeks: questions go to the applicant, a report comes back from a doctor, an underwriter decides. In those six weeks the servers are restarted several times, a new version of the process is published twice, and the calculation service gets a new address.

A run that lives that long meets things a short run never sees. It must survive restarts. It runs on a version of the process that is no longer the newest. It can wait for an answer that never comes. And when it stops, someone must be able to see why and what to do.

## Practice

**Let the run do nothing but wait between its steps, keep in it only what it needs to continue, and decide before each change how runs in flight are treated.**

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

Each wait is a point where the run is stored and nothing runs. A restart or a deployment between two steps does not touch it.

Five rules follow:

1. **A run keeps the version it started with.** Publishing a new version changes new runs. A run in flight finishes on the workflow version, and on the versions of the reusable activities inside it, that were published when it started.
2. **Every change comes with an answer for runs in flight**: let them finish on the old version, or end them and start again, or have operations move them. Choose before publishing.
3. **The run holds references, not content.** The application number, not the application. See [Payloads](payloads.md).
4. **Every wait has a deadline.** See [Deadlines](deadlines.md).
5. **Nothing is held across a wait**: no reservation, no token, no open result of another system that can change. See [Protect an entity](protect-an-entity.md).

## In the workflow

1. Draw every point where the process depends on someone else as a wait: an event, a call-back, a task for a person, a Delay. See [Wait for something outside the workflow](wait-for-an-event.md) and [People in the process](people-in-the-process.md).
2. Open the workflow's **Properties** and choose the **Persistence mode**.
   - **Durable** commits after every activity. Choose it for a process with people in it, and where a step must never run twice after a crash.
   - **Balanced** is used when you choose nothing and the host has no other default. It commits at every wait, fault and completion, and after a number of activities. After a crash the activities since the last commit run again.
   - **Ephemeral** is for short runs whose history is not needed. Do not choose it for a process that waits.
   A wait, a fault and a completion are committed in every mode, so a waiting run survives a restart in each of them. The mode is part of the published version, and a run keeps the mode it started with.
3. After every wait, read again what may have changed. The address, the premium and the status of the policy can be different six weeks later. Read them from the owning system with the reference you kept; do not trust a copy from before the wait.
4. Keep variables few and small. The run's state is written at every commit.
5. Give every wait a deadline path. A run without one can stay open for ever.
6. Release what you hold before a wait and take it again after. Finish the reserved part, release, wait, reserve again.
7. Put the reason for the chosen persistence mode and the rule for runs in flight in the workflow's description.

**When the process changes:**

1. Publish the new version. New runs use it.
2. For a change in a reusable activity, publish the activity, then upgrade and publish each workflow that uses it. A workflow keeps the activity version it was published with until you do.
3. Keep every activity, connection and decision that old runs use available until those runs have ended. A run started on version 3 still calls what version 3 calls.
4. A workflow that a run starts later, through Dispatch Workflow, can be a newer version than the one that existed when the run began. Keep the inputs of such a workflow compatible while older runs can still start it.
5. When old runs must not finish on the old rules, end them through their own "cancel" path and start new ones. Ask operations before you count on moving a run to a new version.

## Provided by the .NET engineer

Nothing is needed to keep a run alive. These keep it healthy:

| What | Why |
|---|---|
| Activities that stay compatible with earlier versions of themselves: no removed input, no changed meaning | So runs that started months ago still work after a deployment |
| Activities that use the operation key the engine gives them for every write to another system | So a step that runs again after a crash does not write twice. See [Undo partial work](undo-partial-work.md) |
| A host default for the persistence mode that fits the organisation | So a process engineer who chooses nothing gets a sound default |
| A view or report of open runs by age and by step | So old runs are seen before a customer calls |
| A store for large content, with activities that take and return references | So the run stays small. See [Payloads](payloads.md) |

Signs that something is missing:

- A deployment is postponed because nobody knows which runs it will break.
- Old runs fault after a release with "unknown input" or "unknown activity".
- A run's state grows with every step.

## Elsa 4 capabilities used

- **Durable runs**: a run is stored at every wait and continues after a restart or on another host.
- **Persistence modes**: Durable, Balanced and Ephemeral, as a host default and per workflow.
- **Pinned versions**: a run keeps the published version it started with; a published workflow keeps the versions of its reusable activities.
- **Delay**, **Event**, **HTTP Endpoint** and user tasks as waits.
- **Timeline and Issues on a run**: the committed steps of a run, its incidents, the suggested next step and the recovery actions the host offers.
- **Park and recovery**: when the host cannot safely complete a delivery to a run, it keeps the run and the delivery, reports the run as parked, and an operator restores or retries it.

## Signs it is going wrong

- Runs that are older than the longest duration the business can explain.
- A run that continues after six weeks with the premium that was calculated on day one.
- A release note that says "wait until all running instances are finished".
- A variable that holds a complete document for the whole life of the run.
- A policy that stays reserved because its run waits for a person.
- Operators who end runs by hand every week.

## Checks

- [ ] Every wait has a deadline path.
- [ ] The persistence mode is chosen on purpose and is not Ephemeral.
- [ ] No variable holds a document, a file or a complete record of another system.
- [ ] Values that can change are read again after every wait.
- [ ] Nothing is reserved while the run waits.
- [ ] The description says how runs in flight are treated when the process changes.
- [ ] Every activity, connection and decision used by a published version stays available while runs of that version exist.
