# Run a job over many items

## Problem

Some work is not started by a customer. Every night all policies that reach their renewal date must be renewed. Every month the premiums are indexed. Every morning the bank statements of the previous day are imported.

Such a job has a schedule, a selection ("which policies?") and work per item ("renew this policy"). The quick way draws all three as one diagram. Then the diagram is copied for every job, one bad policy stops the whole night, and nobody can say in the morning how many items were processed.

## What you get without doing anything

- **Standalone triggers** keep the schedule apart from the diagram: a Cron trigger with a time zone, or a Timer trigger with an interval. A new trigger is paused until you enable it. Operations can pause and enable it without a deployment, and it keeps a history of its deliveries.
- After downtime, a schedule fires the occurrence that was due once and then continues with the next one. It does not replay every missed occurrence. A paused trigger that is enabled again continues from the next future occurrence.
- **Bulk Dispatch Workflows** starts one run per item, with at most 16 in progress at the same time.
- Every item run has its own [incidents](../glossary.md#incident) and its own [incident strategy](../glossary.md#incident-strategy). A failed item does not stop the others.
- A start with an idempotency key is started once.

What is *not* done for you: nothing stops a second run of the same job while the first still runs, nothing pages through the items, and nothing tells you in the morning how the job went. Those are steps you draw.

## Practice

**A job is three parts: a trigger that says when, a job workflow that selects the items, and a per-item workflow that is an ordinary process.**

For example, in an insurance company:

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

"Start renewal per policy" starts one run of the workflow "Renew policy" for each policy in the batch.

| Situation | Use |
|---|---|
| Many items, each a case of its own | **Bulk Dispatch Workflows**, with one **Dispatch Workflow** per item |
| A small set that belongs to one case, such as the documents of one policy | **For Each** inside the run |
| The same job on a second schedule | A second trigger with other input values, not a second workflow |

## Why

- **The per-item workflow is the process.** It knows nothing about the job, so it can also be started for one item by a person or by another process, and it can be tested on its own.
- **One run per item keeps failures small.** One bad item has its own incident. The other items are processed tonight, not tomorrow.
- **Parameters beat copies.** Copies of a job workflow drift apart. An input for what differs keeps one diagram.
- **The schedule is an operations setting.** A trigger can be paused and enabled without a change to a workflow. A schedule read by a script, or a date far in the future that means "off", hides that from operations.
- **Items end at the same time.** Counts kept in a shared variable lose updates. A summary from recorded results does not.

## Rules

1. **The per-item workflow is an ordinary process.** It takes one item as input and has business outcomes. It does not know that it runs in a job.
2. **One job workflow with parameters, not a copy per job.** What differs between two runs of the same kind of job is an input: the selection, the reference date.
3. **The schedule and the on/off switch are settings of the trigger.** They are not in the diagram and not in configuration that a script reads. A job that must not run is paused. It never gets a schedule in the far future.
4. **One item is one run.** An item that fails has its own incident and does not stop the other items.
5. **Each item run is found by its own business key.** Its [correlation id](../glossary.md#correlation-id) is the business key of the item, such as the policy number. The link to the job is an input, the job reference, and the item run records it with its result.
6. **Every job run ends with a summary.** How many items were selected, how many succeeded, how many were rejected, how many failed.
7. **Two runs of the same job do not overlap.** "Open job run" answers **Already running** when the previous run has not finished. See [Survive a repeated request](repeat-safely.md).
8. **Pick the per-item workflow from the list.** A target picked from the list is checked and pinned when the job workflow is published. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## In the workflow

1. Build the per-item workflow first. Declare its inputs: the key of the item, the reference date and the job reference. Choose its incident strategy. See [Tell failure from rejection](fail-and-reject.md). Run it for one item before you build the job.
2. In the per-item workflow, record the result with the job reference, so that the summary can find it.
3. Build the job workflow. Declare what varies as inputs. Do not add a trigger to its diagram when the same job runs on more than one schedule.
4. Start the job workflow with "Open job run", with the outcomes **Opened** and **Already running**. Connect both.
5. Select the items with a selecting activity. It returns one batch at a time and has an outcome that says there are no more items. Paging, cursors and "has next" belong to that activity, not to a script in the workflow.
6. Fan out with **Bulk Dispatch Workflows**:
   - bind **Items** to the batch;
   - put one **Dispatch Workflow** in the **Dispatch** slot and pick the per-item workflow from the list;
   - build its inputs from the current item, and pass the job reference as an input;
   - set its **Correlation id** to the business key of the current item;
   - turn on waiting for completion on that Dispatch Workflow when the job must know how each item ended;
   - use the slots **Child completed** and **Child faulted** for work per ended item, for example "Record failed item".
7. Keep a batch at 1,000 items or fewer. A larger list faults the activity.
8. Do not count results in a variable from the two slots. Let the per-item workflow record its own result, and read the totals after the loop with a summarising activity.
9. Use **For Each** in place of bulk dispatch only for a small set that belongs to one run. A fault in its body is a fault of the whole run, and the incident strategy of that run decides.
10. Create the trigger apart from the workflow, in **Operate → Triggers**: a Cron trigger with its time zone, or a Timer trigger with an interval. Add the job workflow, map fixed values to its inputs, and enable it.
11. When the job is also started by hand or by another system, have the caller send an idempotency key such as the job name and the business date.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A selecting activity per source, which returns a batch of at most 1,000 item keys and the outcome "No more items" | Activity | A script in the job workflow advances a page number or a cursor |
| A selection that marks the items it hands out, or that selects by a state the per-item workflow changes | Activity | A second run picks up the same items as the first |
| "Open job run" with the outcomes Opened and Already running, and a job run record behind it | Activity | Two runs of one job overlap, or a job relies on a setting that allows one run at a time |
| "Record item result", which stores the result with the job reference | Activity | The job workflow pushes results into a list variable after every item |
| "Summarise job run", which returns the totals for a job reference | Activity | The only report of a job is "started" |
| Standalone triggers in the host, with permissions for who may manage, enable and pause them | Host setting | A script reads a schedule or an "enabled" flag from configuration, or a schedule lies far in the future to mean "off" |

When you ask for a selecting activity, give the source, the selection rule, the item key it returns, and how an item that was handed out is kept from the next run.

## Elsa 4 capabilities used

- **Standalone triggers**: Cron (with a time zone) and Timer (an interval), managed apart from the workflow; created paused; enable and pause; several workflows per trigger; fixed or source values mapped to the workflow's inputs; a history of deliveries.
- **[Cron](../reference/activities/scheduling/cron.md)** and **Timer** as start triggers in a diagram, for a workflow with exactly one fixed schedule. The expression is a fixed value and is read in UTC.
- **[Bulk Dispatch Workflows](../reference/activities/runtime/bulk-dispatch-workflows.md)**: one child run per item, 16 in progress at a time, at most 1,000 items, the slots Dispatch, Child completed and Child faulted, and the outcome Done. *Not yet run by the default host.*
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: inputs and a correlation id per item, and waiting for completion. A target picked from the list is checked and pinned at publication.
- **[For Each](../reference/activities/control-flow/for-each.md)**: a loop over a small set inside one run.
- **Incident strategies**: per workflow, what a fault does to the run.
- **Start idempotency key**: a repeated start with the same key returns the first run.

## Checks

- [ ] The per-item workflow can be started for one item without the job.
- [ ] No two job workflows differ only in a name, a key or a schedule.
- [ ] No schedule and no enabled flag is read in a script or a condition.
- [ ] No schedule lies in the far future to keep a job off.
- [ ] No script in a job workflow handles paging.
- [ ] Every Bulk Dispatch Workflows receives at most 1,000 items.
- [ ] No slot of a Bulk Dispatch Workflows writes a variable that is declared outside it.
- [ ] Every Dispatch Workflow that starts an item run sets the item's business key as its correlation id.
- [ ] Every Dispatch Workflow that starts an item run passes the job reference as an input.
- [ ] Every per-item workflow target is picked from the list.
- [ ] Every job workflow ends with a summary step.
- [ ] Every job workflow reports its summary.
- [ ] A second start of a job that is still running ends on a drawn path.
- [ ] No Delay between items slows the job down.
