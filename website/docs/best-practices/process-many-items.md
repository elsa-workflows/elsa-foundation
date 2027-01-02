# Process many items

> **In one sentence:** give each item its own case if it can wait or fail alone, and limit how many run at the same time.

## The problem

A gym renews 8,000 memberships on the first day of the month. One process goes through the list. Item 312 fails, and the process stops. Nobody knows which members have a new contract. The team starts the process again, and 311 members get two invoices.

## What to do

Split the work in three parts:

```mermaid
flowchart LR
    T([Every month]) --> A[Select memberships to renew]
    A --> B[Start one renewal per member]
    B --> R1[Renewal: member 1]
    B --> R2[Renewal: member 2]
    B --> R3[Renewal: member 3]
    R1 --> C[When all have a result:<br/>report totals]
    R2 --> C
    R3 --> C
```

| Part | Its work |
|---|---|
| **The job** | Selects the items, starts the work and reports |
| **The case per item** | Renews one member. It does not know that it is part of a job |
| **The trigger** | Decides when the job starts. A person can also start it |

Then decide:

- **How many at the same time?** Another system can handle only so many. Limit the total, not only each batch.
- **What if one item fails?** The others continue. A person sees the failed ones, and can repeat only those.
- **What if the job runs twice?** Each item has a key, such as member and month. The second time, the item answers "already renewed".
- **What if the previous job still runs?** The new one waits, or does not start.
- **When is the job complete?** When every item has a result. Count selected, renewed, refused and failed.

**One case per item, or one step for all?**

| Use one case per item if | Use one step for the full batch if |
|---|---|
| An item can wait, or needs a person | Items are short and all the same |
| Somebody asks about one item | Nobody asks about one item |
| Items fail for their own reasons | The items succeed or fail together |

## When to use this

Use it when the same work applies to a list that can grow.

Do not use separate cases if all items must succeed together. Then the full set is one case. See [Stay consistent across systems](stay-consistent.md).

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| All items at the same time | The other system stops | Set a limit |
| Repeat the full job after a failure | Items happen twice | Repeat only the failed items, with their key |
| Each failed item repeats at once, without a limit | The overload continues | Wait longer after each attempt, and stop after a few |
| "The job completed" as the result | Nobody sees 37 failures | Report the counts, and who acts on them |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| One case per item | **[Bulk Dispatch Workflows](../reference/activities/runtime/bulk-dispatch-workflows.md)** with a **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** inside. Each item gets its own run, with its key as correlation id |
| Know how each item ended | Let the inner Dispatch Workflow wait for completion |
| Act on an item that failed | The slot **Child faulted** of Bulk Dispatch Workflows runs for each item run that did not complete. Record the item there, and start only the recorded items again |
| An item that did not start | With **Retry failed items** on, a step that faults for one item waits for an operator, while the others continue |
| Short work on a small list, in one run | **[Parallel For Each](../reference/activities/control-flow/parallel-for-each.md)** with a maximum number at the same time, or **[For Each](../reference/activities/control-flow/for-each.md)** one by one |
| No second job at the same time | The activation strategy **Singleton** on the job workflow. See [Activation strategies](../essentials/activation-strategies.md) |
| The schedule | A trigger outside the diagram, or a **[Cron](../reference/activities/scheduling/cron.md)** start |

Bulk Dispatch Workflows, For Each and Parallel For Each each take at most 1,000 items. Select a longer list in batches.

If Dispatch Workflow does not wait, the job starts all item runs and can end first. Then **Singleton** and the limit protect only the job, not the item runs.

Bulk Dispatch Workflows works on at most 16 items at the same time. You cannot change this number. An item that waits keeps one of the 16 places. If items can wait for days, do not let **Dispatch Workflow** wait. Let each item record its own result, and report from those records.

For a lower limit, use **Parallel For Each** with a **Dispatch Workflow** that waits.

Give the item workflow the incident strategy **Fault**. With **Continue with incidents**, a run with a failed step still ends as **Completed**.

With **For Each**, one failed item stops the items after it, with each incident strategy. **Parallel For Each** continues with the other items if you choose **Continue with incidents**.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A step that selects items | At most 1,000 at a time, the answer "No more items", and how to prevent double selection | [Integration activity](building-blocks.md#integration-activity) |
| A step that records the result of one item | The number of the job, and the possible results | [Integration activity](building-blocks.md#integration-activity) |
| A step that reports the totals | Which counts, and for whom | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] One failed item does not stop the others.
- [ ] A second start of the job does no harm.
- [ ] The number at the same time fits the slowest system.
- [ ] The report shows how many items failed.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Limit the number at the same time | **Measured** | Too much work at the same time reduces the total in databases. The right number depends on your systems |
| Limit repeats | **Measured** | In more than half of 21 studied incidents, repeats kept the overload alive |
| One case per item | **Established practice** | We found no comparison with one loop |
| Select, process and report as three parts | **Our choice** | |

## Sources

- R. Agrawal and others, [Concurrency control performance modeling](https://web.eecs.umich.edu/~jag/eecs584/papers/acl.pdf), 1987 (research)
- B. Schroeder and others, [How to determine a good multi-programming level](https://www.cs.cmu.edu/~harchol/Papers/icde06.pdf), 2006 (research, abstract)
- L. Huang and others, [Metastable failures in the wild](https://www.usenix.org/publications/loginonline/metastable-failures-wild), 2022 (research, summary of the authors)
