# Migrating from Elsa 3: audit trail

The Elsa 4 practice is on [Leave a business audit trail](../audit-trail.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In an Elsa 3 set the business record and the technical trace tend to grow into one thing that the workflows maintain themselves:

- A context object is built at the start of a process and passed in and out of nearly every sub-workflow. Scripts add to it as the process goes on: ids of stored snapshots, reservations, errors, rulings. At the end it is saved as "the latest state".
- The incoming message is stored as a snapshot at several named points of the process, and the ids of the snapshots are kept in the context object.
- History records are written to the back office by a separate sub-workflow at the end of the process, behind a feature flag.
- Log persistence is tuned per definition and per activity to keep or drop values from the execution log.

Who decided, on which rules, is not in any of these. The decision is made by a rules service or a script, and the workflow keeps the answer.

In one analysed setup of 220 definitions:

- about 6 definitions existed for the trail: writing history records, saving snapshots, saving the context object;
- the context object was named 1,191 times in 52 definitions;
- snapshots of the message were stored at four named points of the main process, and skipped for batch runs;
- the history records were behind a feature flag;
- a log persistence setting was present on 28 definitions and on 260 activities;
- the set contained one Log activity;
- a fault ended the run before the step that informs the caller. By reading, the history records were written on the successful path only.

## How to recognise it

Search your export for:

- An object that most definitions take as input and return as output, and scripts that add fields to it.
- Steps named history, timeline, audit, snapshot or "save payload".
- Feature flags that switch such steps.
- `logPersistenceMode` in the custom properties of definitions and activities.
- Log activities, and what their messages contain.
- Decisions made by a service or script: is anything stored besides the answer?

For each record you find, ask who reads it and for how long it must exist. Records that only engineers read are technical history. Records that the business or a regulator reads are the business record.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Context object that collects statuses and ids | Gone; the run's timeline and activity records hold what happened |
| "Latest state" saved at the end | Gone |
| Snapshots of the message per stage | Recorded activity inputs and outputs for the technical view; a reference in the business record where the business needs the document |
| History sub-workflow at the end, behind a flag | A recording step after each business event, on every path, with the outcome and the configuration used |
| Answer of a rules service without its reasons | Evaluate Decision with the responsible rules and the table version selected on the step, or a decision activity that returns rule set, version and reasons |
| Log persistence settings | Capture and retention settings of the host |
| Log to named sinks | Log to the host's logging, routed by category |

## What the converter does

- Log converts to Log. Message, level, category and attributes carry over. Every converted Log warns `ELS3-BEHAVIOUR-LOG-DESTINATION`: the entry now goes to the host's own logging under the step's category, with the workflow instance id only. Arguments given as an object are filled by placeholder name (`ELS3-BEHAVIOUR-LOG-ARGUMENTS-BY-NAME`).
- A Log with named sinks is refused (`ELS3-ACTIVITY-REMOVED-INPUT-BOUND`), and a Log with a null message is refused (`ELS3-ACTIVITY-NULL-UNCONVERTIBLE`).
- A commit strategy on a workflow converts with the warning `ELS3-BEHAVIOUR-COMMIT-STRATEGY-NOT-CARRIED`; the persistence mode of the workflow decides when state is saved.
- The context object, the snapshot steps and the history sub-workflow convert as the variables, scripts and calls they are.
- Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the business events that must be recorded, with reader and retention | Domain expert and compliance, with a workflow engineer |
| Build the recording activity for the system of record | Platform team |
| Place a recording step after each event, also on rejection and cancellation paths | Workflow engineer |
| Make decisions and calls to configurable services return the name and version of what answered, with the reasons | Platform team and domain expert |
| Set capture and retention of run history on the host; route Log categories | Platform team and operations |
| Remove the context object's status fields, the snapshot steps and the "latest state" save | Workflow engineer |
| Review Log messages for personal data | Workflow engineer |

A sound order is: agree the list of business events first. Remove the hand-made trail only after the recording steps exist, and do it together with the work on [Keep process context through the steps](../carry-context.md), because both remove the same object.
