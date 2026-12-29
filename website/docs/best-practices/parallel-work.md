# Do work in parallel

## Problem

To assess an application, the process needs three things: a credit check, the claims history and a check of the address. None of them needs the result of another. One after the other, they take the sum of their durations. At the same time, they take as long as the slowest.

Parallel work has two traps. First, the workflow engineer draws steps side by side that depend on each other, and the workflow works on most days. Second, two paths write the same variable. Then the result depends on the path that completed last.

## What Elsa 4 does for you

- Several connections that leave one step start several paths side by side.
- A step with several incoming connections waits for the paths that can still arrive. There is no separate join step. A path that the run did not take does not block the join.
- **Parallel** runs named branches together and completes when all have completed. With the incident strategy Fault, a faulted branch faults the Parallel. With Continue with incidents, the other branches continue, and the Parallel completes with Done when no branch runs.
- **Send HTTP Request** runs its call outside the turn of the run. Thus calls in parallel paths overlap.
- When paths write the same variable, the draft shows a warning that names the variable and the steps that write it.
- If a write replaces a newer value of a variable, the host reports a lost update as a warning on the step.

Elsa 4 does not do this for you: the warning does not stop the publication. The host does not decide which write to a shared variable must win. The host schedules parallel paths together. Each path continues when it has work to do. The paths are not threads.

## Practice

**Run steps side by side only when no step needs the result of another. Let each path keep its own result. Combine the results after the join.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive application] --> B[Check credit]
    A --> C[Get claims history]
    A --> D[Check address]
    B --> E[Assess application]
    C --> E
    D --> E
```

| Situation | Use |
|---|---|
| A few fixed paths in a flowchart | One connection for each path from the step before the split. Join at the step that needs all results |
| One closed block of paths inside a larger sequence | **Parallel** |
| The case decides which paths run | **Switch** in the **Match any** mode |
| Many items of the same kind | **Bulk Dispatch Workflows**, see [Run a job over many items](process-many-items.md) |
| A deadline next to a wait | Two paths that do not join, see [Act when something takes too long](deadlines.md) |

## Why

- **A path that reads the result of another path is a hidden sequence.** It works on the days when the other path is faster. It fails on the other days.
- **Two paths that write one variable give a result that depends on timing.** The last committed write wins, and that write can be different in each run.
- **A failure in one path is a failure of the whole.** The step after the join needs every result. An answer such as "no history found" is an outcome of the path, not a failure. See [Tell failure from rejection](fail-and-reject.md).
- **Parallel is for steps that wait.** Calls to other systems, events and people's tasks overlap. Steps that only calculate gain nothing when you draw them side by side.

## Rules

1. **Independent means: no path reads what another path writes.** If the address check needs the corrected name from the credit check, they are a sequence.
2. **Each path writes its own variables.**
3. **Combine after the join, in one step.** The step after the join reads the three results. It makes what the process needs.
4. **Every path reaches the join.** If the case may not need a path, decide inside the path. Let the path complete with an empty result.
5. **Draw side by side only steps that wait.**
6. **Do not draw one path per item of a list.** See [Run a job over many items](process-many-items.md).

## In the workflow

**With fixed paths in a flowchart:**

1. Draw one connection per path from the step before the split.
2. Keep the result of each path in its own variable: "credit result", "claims history", "address result".
3. Connect every path to the step that needs all results. That step waits for every incoming path that still runs. A decision before a path can send the run another way. That path then does not block the join.
4. Do not connect a path back into the middle of another path. Join once, at the step that needs everything.

**With the Parallel activity:** add **Parallel**. Give each branch a name and one activity. If the branch has several steps, use a sequence. Parallel completes with Done when every branch has completed. If the parallel part is one closed block inside a larger sequence, use Parallel.

**Act on every warning about shared writes.** When paths write the same variable, the draft shows a warning. You can still publish the workflow. Treat the warning as a defect. Remove it in one of three ways:

- Put the writes on one path.
- Give each path its own variable.
- Write once after the join.

After a run, open the **Variables** tab of the run. Find the writes that overwrote the write of another path.

**When the case may not need one path:** decide inside the path. Let the path complete with an empty result. Do not remove the path from the join on some days.

**When the case decides which paths run:** use **Switch** in the **Match any** mode. Every case that matches runs, and the Switch continues when all of them have completed.

**For many items of the same kind**, such as every policy in a renewal batch, do not draw paths. Use **Bulk Dispatch Workflows**. It starts one run for each item, with a fixed number of runs in progress at the same time. See [Run a job over many items](process-many-items.md).

**A deadline next to a wait** is also two paths that leave one step, but they do not join. See [Act when something takes too long](deadlines.md).

## Building blocks

The pattern itself needs no building block. These building blocks decide if it works well:

| Building block | Kind | You need it when |
|---|---|---|
| Connector activities that are safe to run next to each other: no shared data, one result for each call | Connector activity | Two paths that call the same system get each other's results |
| Connector activities that run their call in the background, so that a slow call does not delay the other paths | Connector activity | The diagram has parallel paths, but the calls still take the sum of their durations |
| Activities that return their result and do not write workflow variables themselves | Activity | A script after the join repairs a variable that two paths wrote, or the validation cannot see a write |
| A limit for each connection on calls at the same time, where the other system needs one | Host setting | Parallel paths and parallel runs overload another system |
| One activity that updates a counter or a balance in the system that owns it | Connector activity | Several paths update a shared total in a workflow variable |

## Elsa 4 capabilities used

- **[Flowchart paths](../reference/activities/flowchart/flowchart.md)**: several connections from one step start several paths.
- **Implicit join**: a step with several incoming connections waits for the paths that can still arrive. There is no separate join step.
- **[Parallel](../reference/activities/control-flow/parallel.md)**: named branches start together. Parallel gives Done when all branches have completed. With the incident strategy Fault, a faulted branch faults the Parallel. With Continue with incidents, the other branches continue, and the Parallel completes with Done when no branch runs.
- **[Switch](../reference/activities/control-flow/switch.md)** in the **Match any** mode: every case that matches runs. The Switch waits for all of them.
- **Variable write order**: one run never applies two writes at the same moment. Among writes without a defined order, the last committed write wins. Draft validation reports these writes.
- **Variable changes per step**: when the workflow records values, the inspection of a step lists the variables that it changed. The Variables tab of a run shows the current values. If a write replaces a newer value, the step gets a warning that names both writers.
- **[Send HTTP Request](../reference/activities/http/send-http-request.md)**: runs its call outside the turn of the run. So calls in parallel paths overlap.
- **Installed activities that run in the background**: an activity built in code that does its work outside the turn of the run. So calls in parallel paths overlap.
- **[Bulk Dispatch Workflows](../reference/activities/runtime/bulk-dispatch-workflows.md)**: one run per item of a list, with a fixed number in progress at the same time.

## Checks

- [ ] No path reads a variable that another path of the same split writes.
- [ ] No two paths write the same variable.
- [ ] The draft shows no warning about writes without a defined order.
- [ ] No run of the workflow shows a write that overwrote another path.
- [ ] Every path of a split reaches the same join, or ends on purpose.
- [ ] One step after the join combines the results.
- [ ] No step after the join only repairs a variable that two paths wrote.
- [ ] A business answer of a path is an outcome or a result, not a fault.
- [ ] No path contains a step whose only job is to wait for another path.
- [ ] No split has one path per item of a list.
