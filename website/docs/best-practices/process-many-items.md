---
id: process-many-items
title: Run a job over many items
principles: [diagram-is-the-procedure, vary-by-data, no-process-no-workflow, pass-data-narrowly]
capabilities: [standalone-triggers, cron, timer, bulk-dispatch-workflows, dispatch-workflow, for-each, incident-strategies, start-idempotency-key]
evidence: field
---

# Run a job over many items

## Problem

Some work is not started by a customer. Every night all policies that reach their renewal date must be renewed. Every month the premiums are indexed. Every morning the bank statements of the previous day are imported.

Such a job has a schedule, a selection ("which policies?") and work per item ("renew this policy"). When these three are drawn as one diagram, the diagram is copied for every job, one bad policy stops the whole night, and nobody can say in the morning how many items were processed.

## Practice

**A job is three parts: a trigger that says when, a job workflow that selects the items, and a per-item workflow that is an ordinary process.**

```mermaid
flowchart TB
    T([Trigger: every night at 01:00]) --> O[Open job run]
    O -->|Opened| S[Select next batch of policies]
    O -->|Already running| X[End: nothing to do]
    S -->|Batch found| B[Start renewal per policy]
    B --> S
    S -->|No more policies| R[Summarise job run]
    R --> N[Report result]
```

"Start renewal per policy" starts one run of the workflow "Renew policy" for each policy in the batch. That workflow knows nothing about the job. It can also be started for one policy by a person or by another process.

Five rules follow:

1. **The per-item workflow is an ordinary process.** It takes one item as input and has business outcomes. It does not know that it runs in a job.
2. **One job workflow with parameters, not a copy per job.** What differs between two runs of the same kind of job is an input: the selection, the reference date.
3. **The schedule and the on/off switch are settings of the trigger.** They are not in the diagram and not in configuration that a script reads. A job that must not run is paused. It never gets a schedule in the far future.
4. **One item is one run.** An item that fails has its own incident and does not stop the other items.
5. **Every job run ends with a summary.** How many items were selected, how many succeeded, how many were rejected, how many failed.

## In the workflow

1. Build the per-item workflow first. Declare its inputs (the key of the item, the reference date) and choose its incident strategy. See [Tell failure from rejection](fail-and-reject.md). Run it for one item before you build the job.
2. Build the job workflow. Declare what varies as inputs. Do not add a trigger to its diagram when the same job runs on more than one schedule.
3. Select the items with a selecting activity. It returns one batch at a time and has an outcome that says there are no more items. Paging, cursors and "has next" belong to that activity, not to a script in the workflow.
4. Fan out with **Bulk Dispatch Workflows**:
   - bind **Items** to the batch;
   - put one **Dispatch Workflow** in the **Dispatch** slot, name the per-item workflow, and build its inputs from the current item;
   - turn on waiting for completion on that Dispatch Workflow when the job must know how each item ended;
   - use the slots **Child completed** and **Child faulted** for work per ended item, for example "Record failed item".
5. Keep a batch at 1,000 items or fewer. A larger list faults the activity. At most 16 items are in progress at the same time; the next one starts when one ends.
6. Leave the correlation id of the Dispatch Workflow empty when all item runs must be found under the job run: they then get the correlation id of the job run. See [Keep process context](carry-context.md).
7. Do not count results in a variable from the two slots. Items end at the same time and updates get lost. Let the per-item workflow record its own result, and read the totals after the loop with a summarising activity.
8. Use **For Each** in place of bulk dispatch only for a small set that belongs to one run, such as the documents of one policy. A fault in its body is a fault of the whole run, and the incident strategy of that run decides.
9. Create the trigger apart from the workflow, in **Operate → Triggers**: a Cron trigger with its time zone, or a Timer trigger with an interval. Add the job workflow, map fixed values to its inputs, and enable it. A new trigger is paused until you enable it.
10. Keep two runs of the same job apart. See [Survive a repeated request](repeat-safely.md): a start by hand or by another system carries an idempotency key such as the job name and the business date, and "Open job run" answers **Already running** when the previous run has not finished.

A second schedule for the same job is a second trigger with other input values. It is not a second workflow.

## Provided by the .NET engineer

| What | Why |
|---|---|
| A selecting activity per source, which returns a batch of at most 1,000 item keys and the outcome "No more items" | So paging is not drawn or scripted |
| A selection that marks the items it hands out, or that selects by a state the per-item workflow changes | So a second run does not pick up the same items |
| "Open job run" with the outcomes Opened and Already running, and a job run record behind it | So two runs of one job do not overlap |
| "Record item result" for the per-item workflow, and "Summarise job run" that returns the totals | So the summary does not depend on a shared variable |
| The standalone trigger features in the host, with permissions for who may manage, enable and pause | So operations switches a job on and off without a deployment |

Signs that something is missing:

- A script in the job workflow advances a page number or a cursor.
- A script reads a schedule or an "enabled" flag from configuration.
- The job workflow pushes results into a list variable after every item.

## Elsa 4 capabilities used

- **Standalone triggers**: Cron (with a time zone) and Timer (an interval), managed apart from the workflow; created paused; enable and pause; several workflows per trigger; fixed or source values mapped to the workflow's inputs; a history of deliveries.
- **Cron** and **Timer** as start triggers in a diagram, for a workflow with exactly one fixed schedule. The expression is a fixed value and is read in UTC.
- **Bulk Dispatch Workflows**: one child run per item, 16 in progress at a time, at most 1,000 items, the slots Dispatch, Child completed and Child faulted, and the outcome Done.
- **Dispatch Workflow**: inputs per item, waiting for completion, and the parent's correlation id when its own is empty.
- **For Each**, for a small set inside one run.
- **Incident strategies**, per workflow.
- **Start idempotency key**.

After downtime a schedule fires the occurrence that was due once and then continues with the next one. It does not replay every missed occurrence. A paused trigger that is enabled again continues from the next future occurrence.

## Signs it is going wrong

- One trigger workflow per job, each a copy of the others with one name changed.
- A schedule far in the future that means "off".
- A diagram that asks "started by the schedule?" before most steps.
- One failed item ends the run, and the remaining items wait until the next night.
- The only report of a job is "started".
- A fixed delay between items to slow the job down.

## Checks

- [ ] The per-item workflow can be started for one item without the job.
- [ ] No two job workflows differ only in a name, a key or a schedule.
- [ ] No schedule and no enabled flag is read in a script or a condition.
- [ ] No schedule lies in the far future to keep a job off.
- [ ] No script in a job workflow handles paging.
- [ ] Every Bulk Dispatch Workflows receives at most 1,000 items.
- [ ] No slot of a Bulk Dispatch Workflows writes a variable that is declared outside it.
- [ ] Every job workflow ends with a summary step and reports it.
- [ ] A second start of a job that is still running ends on a drawn path.
