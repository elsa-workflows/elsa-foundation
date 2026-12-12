# Migrating from Elsa 3: audit trail

The Elsa 4 practice is on [Leave a business audit trail](../audit-trail.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

In an Elsa 3 set, the business record and the technical trace often become one thing. The workflows maintain this thing themselves:

- A workflow builds a context object at the start. It passes the object in and out of nearly every sub-workflow. Scripts add data to it during the run: ids of stored snapshots, reservations, failures, rulings. At the end, a step saves it as "the latest state".
- Steps store the incoming message as a snapshot at several named points of the workflow. The context object keeps the ids of the snapshots.
- A separate sub-workflow writes history records to the back office at the end of the workflow. A feature flag switches this sub-workflow.
- Log persistence settings on each definition and each activity keep or drop values from the execution log.

None of these records shows who decided, and on which rules. A rules service or a script makes the decision, and the workflow keeps only the answer.

In one analysed setup of 220 definitions:

- about 6 definitions existed for the trail: they wrote history records, saved snapshots and saved the context object;
- 52 definitions named the context object, 1,191 times in total;
- the main workflow stored snapshots of the message at four named points. Batch runs skipped them;
- a feature flag switched the history records;
- 28 definitions and 260 activities had a log persistence setting;
- the set contained one Log activity;
- a fault ended the run before the step that informs the caller. So, from a reading of the definitions, the workflows wrote the history records only on the successful path.

## How to recognise it

Search your export for:

- An object that most definitions take as input and return as output, and scripts that add fields to it.
- Steps named history, timeline, audit, snapshot or "save payload".
- Feature flags that switch such steps.
- `logPersistenceMode` in the custom properties of definitions and activities.
- Log activities, and what their messages contain.
- Decisions that a service or a script makes. Does anything store more than the answer?

For each record that you find, ask who reads it and how long it must exist. Records that only engineers read are technical history. Records that the business or a regulator reads are the business record.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Context object that collects statuses and ids | Gone. The timeline of the run and the activity records hold what happened |
| "Latest state" saved at the end | Gone |
| Snapshots of the message for each stage | Recorded activity inputs and outputs for the technical view. A reference in the business record where the business needs the document |
| History sub-workflow at the end, behind a flag | A recording step after each business event, on every path, with the outcome and the configuration that the step used |
| Answer of a rules service without its reasons | Evaluate Decision with the responsible rules and the table version selected on the step. Or a decision activity that returns the rule set, the version and the reasons |
| Log persistence settings | Capture and retention settings of the host |
| Log to named sinks | Log to the logging of the host, routed by category |

## What the converter does

- The converter changes a Log into a Log. Message, level, category and attributes stay. Every converted Log gives the warning `ELS3-BEHAVIOUR-LOG-DESTINATION`. The entry now goes to the logging of the host, under the category of the step, with only the id of the run. The converter fills arguments given as an object by placeholder name (`ELS3-BEHAVIOUR-LOG-ARGUMENTS-BY-NAME`).
- The converter refuses a Log with named sinks (`ELS3-ACTIVITY-REMOVED-INPUT-BOUND`). It refuses a Log with a null message (`ELS3-ACTIVITY-NULL-UNCONVERTIBLE`).
- The converter changes a commit strategy on a workflow and gives the warning `ELS3-BEHAVIOUR-COMMIT-STRATEGY-NOT-CARRIED`. The persistence mode of the workflow decides when the host saves the state.
- The context object, the snapshot steps and the history sub-workflow become the variables, scripts and calls that they are.
- The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the business events that the workflow must record, with the reader and the retention | Domain expert and compliance, with a workflow engineer |
| Build the recording activity for the system of record | Platform team |
| Place a recording step after each event, also on the paths for a rejection and a cancellation | Workflow engineer |
| Make decisions and calls to configurable services return the name and the version of what answered, with the reasons | Platform team and domain expert |
| Set the capture and the retention of the run history on the host. Route the Log categories | Platform team and operator |
| Remove the status fields of the context object, the snapshot steps and the "latest state" save | Workflow engineer |
| Examine Log messages for personal data | Workflow engineer |

A sound order is:

1. Agree the list of business events.
2. Build the recording steps.
3. Remove the hand-made trail. Do this together with the work on [Keep process context through the steps](../carry-context.md), because both remove the same object.
