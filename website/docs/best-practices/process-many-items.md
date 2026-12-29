# Run a job over many items

## Problem

A customer does not start some work. Every night, the business must renew all policies that reach their renewal date. Every month, the business indexes the premiums. Every morning, an import reads the bank statements of the previous day.

Such a job has a schedule, a selection ("which policies?") and work per item ("renew this policy"). The quick way draws all three as one diagram. Then each job gets a copy of the diagram. One bad policy stops the whole night. And in the morning, nobody can say how many items the job processed.

## What Elsa 4 does for you

- **Standalone triggers** keep the schedule apart from the diagram: a Cron trigger with a time zone, or a Timer trigger with an interval. A new trigger stays paused until you enable it. The operator can pause and enable it without a new version of the workflow. The trigger keeps a history of its deliveries.
- After downtime, a schedule fires the occurrence that was due once. Then it continues with the next occurrence. It does not fire again each missed occurrence. If you enable a paused trigger again, it continues from the next future occurrence.
- Every item run has its own [incidents](../glossary.md#incident) and its own [incident strategy](../glossary.md#incident-strategy). A failed item does not stop the others.
- If a start through the runtime API or a standalone HTTP trigger carries an idempotency key, the host starts the run once for that published version. This holds while the host still keeps the key, one hour by default for the runtime API. A later repeat starts a new run. See [Survive a repeated request](repeat-safely.md).

What Elsa 4 does *not* do for you:

- Without an [activation strategy](../essentials/activation-strategies.md), nothing stops a second run of the same job while the first run continues.
- Nothing reads the items page by page.
- Nothing tells you in the morning how the job went.

You draw these steps.

## Practice

**A job has three parts: a trigger that says when, a job workflow that selects the items, and an ordinary per-item workflow.**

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

- **The per-item workflow automates the business process.** It knows nothing about the job. So a person or another workflow can also start it for one item. And you can test it alone.
- **One run per item keeps failures small.** One bad item has its own incident. The host processes the other items tonight, not tomorrow.
- **Inputs are better than copies.** Copies of a job workflow become different over time. An input for the differences keeps one diagram.
- **The schedule is a setting for the operator.** The operator can pause and enable a trigger without a change to a workflow. A schedule in a script, or a date far in the future that means "off", hides that from the operator.
- **Items end at the same time.** Counts in a shared variable lose updates. A summary from recorded results does not.

## Rules

1. **The per-item workflow is an ordinary workflow.** It takes one item as input and has business outcomes. It does not know that it runs in a job.
2. **Use one job workflow with inputs, not a copy per job.** If two runs of the same kind of job differ, the difference is an input: the selection, the reference date.
3. **The schedule and the on/off switch are settings of the trigger.** They are not in the diagram, and not in a setting that a script reads. Pause a job that must not run. Never give it a schedule in the far future.
4. **One item is one run.** An item that fails has its own incident. It does not stop the other items.
5. **You find each item run by its own business key.** Its [correlation id](../glossary.md#correlation-id) is the business key of the item, such as the policy number. The link to the job is an input, the job reference. The item run records the job reference with its result.
6. **Every job run ends with a summary.** The summary gives the number of items that the job selected, that succeeded, that the business rejected, and that failed.
7. **Two runs of the same job do not overlap.** If the previous run has not finished, "Open job run" answers **Already running**. See [Survive a repeated request](repeat-safely.md).
8. **Select the per-item workflow from the list.** When you publish the job workflow, the host checks and pins a target from the list. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## In the workflow

1. Make the per-item workflow first. Declare its inputs: the key of the item, the reference date and the job reference.
   Choose its incident strategy. See [Tell failure from rejection](fail-and-reject.md). Run it for one item before you make the job.
2. In the per-item workflow, record the result with the job reference. Then the summary can find it.
3. Make the job workflow. Declare the differences between jobs as inputs. If the same job runs on more than one schedule, do not add a trigger to its diagram.
4. Start the job workflow with "Open job run", with the outcomes **Opened** and **Already running**. Connect both.
5. Select the items with a selection activity. It returns one batch at a time. It has an outcome that says that there are no more items.
   Pages, cursors and "has next" belong to that activity, not to a script in the workflow.
6. Start the item runs with **Bulk Dispatch Workflows**:
   - Bind **Items** to the batch.
   - Put one **Dispatch Workflow** in the **Dispatch** slot. Select the per-item workflow from the list.
   - Make its inputs from the current item. Give the job reference as an input.
   - Set its **Correlation ID** to the business key of the current item.
   - If the job must know how each item ended, set that Dispatch Workflow to wait for completion.
   - Use the slots **Child completed** and **Child faulted** for work per ended item, for example "Record failed item".
7. Keep a batch at 1,000 items or fewer. A larger list makes the activity fault.
8. Do not count results in a variable from the two slots. Let the per-item workflow record its own result. After the loop, read the totals with a summary activity.
9. Use **For Each** in place of bulk dispatch only for a small set that belongs to one run. A fault in its body is a fault of the whole run. The incident strategy of that run decides.
10. Create the trigger apart from the workflow, in **Operate → Triggers**. Use a Cron trigger with its time zone, or a Timer trigger with an interval.
    Add the job workflow. Map fixed values to its inputs. Enable the trigger.
11. If a person or another system also starts the job, tell the caller to send an idempotency key. An example is the job name and the business date.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A selection activity per source, which returns a batch of at most 1,000 item keys and the outcome "No more items" | Activity | A script in the job workflow moves a page number or a cursor forward |
| A selection that marks the items it gives out, or that selects by a state that the per-item workflow changes | Activity | A second run takes the same items as the first |
| "Open job run" with the outcomes Opened and Already running, and a job run record behind it | Activity | Two runs of one job overlap. Or the process must act on a second start, and Singleton only refuses it |
| "Record item result", which stores the result with the job reference | Activity | The job workflow adds results to a list variable after every item |
| "Summarise job run", which returns the totals for a job reference | Activity | The only report of a job is "started" |
| Standalone triggers in the host, with permissions for who may manage, enable and pause them | Host setting | A script reads a schedule or an "enabled" flag from a setting. Or a schedule is far in the future to mean "off" |

When you ask for a selection activity, give the source, the selection rule and the item key that it returns. Also say how the activity keeps an item that it gave out from the next run.

## Elsa 4 capabilities used

- **Standalone triggers**: Cron (with a time zone) and Timer (an interval) live apart from the workflow and keep a history of deliveries. You enable or pause a trigger, which is paused when you create it. One trigger starts several workflows and maps fixed or source values to their inputs.
- **[Cron](../reference/activities/scheduling/cron.md)** and **[Timer](../reference/activities/scheduling/timer.md)**: start triggers in a diagram, for a workflow with exactly one fixed schedule. The expression is a fixed value. The host reads it in UTC.
- **[Bulk Dispatch Workflows](../reference/activities/runtime/bulk-dispatch-workflows.md)**: starts one child run per item, with 16 in progress at a time and at most 1,000 items. Its slots are Dispatch, Child completed and Child faulted. Child faulted also runs for a child that was cancelled, and for one that ended as DispatchFailed. Its outcome is Done.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: passes inputs and a correlation id per item. It can wait for completion. The host checks the inputs of a target from the list at publication.
- **Dispatch target pinning**: a caller keeps the version of a target picked from the list that was published with the caller, until you publish the caller again.
- **[For Each](../reference/activities/control-flow/for-each.md)**: a loop over a small set inside one run.
- **Incident strategies**: per workflow, what a fault does to the run.
- **[Activation strategies](../essentials/activation-strategies.md)**: with Singleton, the host refuses a start of the workflow while another run of it is active. With Correlated singleton, it does so per correlation id. The host does not start a refused run later.
- **Start idempotency key**: a repeated start with the same key returns the first run, while the host keeps the key.

## Checks

- [ ] A person can start the per-item workflow for one item without the job.
- [ ] No two job workflows differ only in a name, a key or a schedule.
- [ ] No script or condition reads a schedule or an enabled flag.
- [ ] No schedule is in the far future to keep a job off.
- [ ] No script in a job workflow moves a page number or a cursor forward.
- [ ] Every Bulk Dispatch Workflows receives at most 1,000 items.
- [ ] No slot of a Bulk Dispatch Workflows writes a variable that is declared outside it.
- [ ] Every Dispatch Workflow that starts an item run sets the business key of the item as its correlation id.
- [ ] Every Dispatch Workflow that starts an item run gives the job reference as an input.
- [ ] Every per-item workflow target comes from the list.
- [ ] Every job workflow ends with a summary step.
- [ ] Every job workflow reports its summary.
- [ ] A second start of a job that still runs ends on a drawn path.
- [ ] No Delay between items makes the job slower.
