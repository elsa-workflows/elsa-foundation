# Do work in parallel

## Problem

To assess an application the process needs three things: a credit check, the claims history and a check of the address. None of them needs the result of another. Done one after the other they take the sum of their durations. Done at the same time they take as long as the slowest.

Parallel work has two traps. Steps that do depend on each other get drawn side by side, and the process works on most days. And two branches write the same variable, so the result depends on which one finished last.

## What you get without doing anything

- Several connections that leave one step start several paths side by side.
- A step with several incoming connections waits for the paths that can still arrive. There is no separate join step. A path that was not taken does not hold the join up.
- **Parallel** runs named branches together and completes when all have completed. A faulted branch faults the Parallel.
- **Send HTTP Request** runs its call outside the run's own turn, so calls in parallel branches overlap.
- When branches write the same variable, the draft shows a warning that names the variable and the steps that write it.
- After a run, the **Variables** tab shows the write history of each variable and the writes that overwrote another branch.

Not done for you: the warning does not stop publication, and the engine does not decide which branch should win. Parallel branches are scheduled together and each makes progress when it has something to do. They are not threads.

## Practice

**Run steps side by side only when none of them needs another's result, let each branch keep its own result, and combine the results after the branches have joined.**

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
| A few fixed branches in a flowchart | One connection per branch from the step before the split; join at the step that needs all results |
| One closed block of branches inside a larger sequence | **Parallel** |
| The case decides which branches run | **Switch** in the MatchAny mode |
| Many items of the same kind | **Bulk Dispatch Workflows**, see [Run a job over many items](process-many-items.md) |
| A deadline next to a wait | Two paths that do not join, see [Act when something takes too long](deadlines.md) |

## Why

- **A branch that reads another's result is a hidden sequence.** It works on the days the other branch is faster, and fails on the others.
- **Two branches that write one variable give a result that depends on timing.** The last write that is committed wins, and that can differ from run to run.
- **A failure in one branch is a failure of the whole.** The step after the join needs every result. An answer such as "no history found" is an outcome of the branch, not a failure. See [Tell failure from rejection](fail-and-reject.md).
- **Parallel is for steps that wait.** Calls to other systems, events and people's tasks overlap. Steps that only compute gain nothing from being drawn side by side.

## Rules

1. **Independent means: no branch reads what another branch writes.** If the address check needs the corrected name from the credit check, they are a sequence.
2. **Each branch writes its own variables.**
3. **Combine after the join, in one step.** The step after the join reads the three results and builds what the process needs.
4. **Every branch reaches the join.** When a branch may be skipped, decide inside the branch and let it complete with an empty result.
5. **Draw side by side only steps that wait.**
6. **Do not draw one branch per item of a list.** See [Run a job over many items](process-many-items.md).

## In the workflow

**With fixed branches in a flowchart:**

1. Draw one connection per branch from the step before the split.
2. Capture each branch's result in a variable of its own: "credit result", "claims history", "address result".
3. Connect every branch to the step that needs all results. That step waits for every incoming path that is still under way. A path that was not taken, because a decision before it went another way, does not hold the join up.
4. Do not connect a path back into the middle of another branch. Join once, at the step that needs everything.

**With the Parallel activity:** add **Parallel**, give each branch a name and one activity (a sequence when the branch has several steps). Parallel completes with Done when every branch has completed. Use it when the parallel part is one closed block inside a larger sequence.

**Resolve every warning about shared writes.** When branches write the same variable, the draft shows a warning. The workflow can still be published. Treat the warning as a defect and resolve it in one of three ways: put the writes on one path, give each branch its own variable, or write once after the join. After a run, check the **Variables** tab of the run for writes that overwrote another branch.

**When one branch may be skipped:** decide inside the branch and let it complete with an empty result. Do not leave the branch out of the join on some days.

**When the case decides which branches run:** use **Switch** in the MatchAny mode. Every case that matches runs, and the Switch continues when all of them have completed.

**For many items of the same kind**, such as every policy in a renewal batch, do not draw branches. Use **Bulk Dispatch Workflows**: one run per item, with a fixed number in progress at the same time. See [Run a job over many items](process-many-items.md).

**A deadline next to a wait** is also two paths that leave one step, but they do not join. See [Act when something takes too long](deadlines.md).

## Building blocks

Nothing is needed for the pattern itself. These decide whether it works well:

| Building block | Kind | You need it when |
|---|---|---|
| Connector activities that are safe to run next to each other: no shared state, one result per call | Connector activity | Two branches that call the same system get each other's results |
| Connector activities that run their call in the background, so that a slow call does not hold up the other branches | Connector activity | Parallel branches are drawn and the calls still take the sum of their durations |
| Activities that return their result and do not write workflow variables themselves | Activity | A script after the join repairs a variable that two branches wrote, or the validation cannot see a write |
| A limit per connection on calls at the same time, where the other system needs one | Host setting | Parallel branches and parallel runs overload another system |
| One activity that updates a counter or a balance in the system that owns it | Connector activity | Several branches update a shared total in a workflow variable |

## Elsa 4 capabilities used

- **[Flowchart paths](../reference/activities/flowchart/flowchart.md)**: several connections from one step start several paths.
- **Implicit join**: a step with several incoming connections waits for the paths that can still arrive. There is no separate join step.
- **[Parallel](../reference/activities/control-flow/parallel.md)**: named branches that start together; Done when all have completed; a faulted branch faults the Parallel.
- **[Switch](../reference/activities/control-flow/switch.md)** in the MatchAny mode: every matching case runs; the Switch waits for all of them.
- **Variable write order**: one run never applies two writes at the same moment; among writes without a defined order the last committed one wins; draft validation reports them.
- **Variable write history**: per run, the writes to each variable in commit order, the winning write, and the writes that overwrote a concurrent branch.
- **[Send HTTP Request](../reference/activities/http/send-http-request.md)** runs its call outside the run's own turn, so calls in parallel branches overlap.
- **Installed activities that run in the background**: an activity built in code that runs its work outside the run's own turn, so calls in parallel branches overlap. *Not yet run by the default host.*
- **[Bulk Dispatch Workflows](../reference/activities/runtime/bulk-dispatch-workflows.md)**: one run per item of a list, with a fixed number in progress at the same time. *Not yet run by the default host.*

## Checks

- [ ] No branch reads a variable that another branch of the same split writes.
- [ ] No two branches write the same variable.
- [ ] The draft shows no warning about writes without a defined order.
- [ ] No run of the workflow shows a write that overwrote another branch.
- [ ] Every branch of a split reaches the same join, or ends on purpose.
- [ ] The results are combined in one step after the join.
- [ ] No step after the join only repairs a variable that two branches wrote.
- [ ] A business answer of a branch is an outcome or a result, not a fault.
- [ ] No branch contains a step whose only job is to wait for another branch.
- [ ] No split has one branch per item of a list.
