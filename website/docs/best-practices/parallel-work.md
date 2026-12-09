---
id: parallel-work
title: Do work in parallel
principles: [diagram-is-the-procedure, pass-data-narrowly]
capabilities: [parallel, flowchart-paths, implicit-join, variable-write-order, variable-write-history, bulk-dispatch]
evidence: none
---

# Do work in parallel

## Problem

To assess an application the process needs three things: a credit check, the claims history and a check of the address. None of them needs the result of another. Done one after the other they take the sum of their durations. Done at the same time they take as long as the slowest.

Parallel work has two traps. Steps that do depend on each other get drawn side by side, and the process works on most days. And two branches write the same variable, so the result depends on which one finished last.

## Practice

**Run steps side by side only when none of them needs another's result, let each branch keep its own result, and combine the results after the branches have joined.**

```mermaid
flowchart LR
    A[Receive application] --> B[Check credit]
    A --> C[Get claims history]
    A --> D[Check address]
    B --> E[Assess application]
    C --> E
    D --> E
```

Three connections leave "Receive application", so three paths run side by side. "Assess application" has three incoming connections and starts when all three have arrived.

Five rules follow:

1. **Independent means: no branch reads what another branch writes.** If the address check needs the corrected name from the credit check, they are a sequence.
2. **Each branch writes its own variables.** When two branches write one variable, the last write that is committed wins, and that can differ from run to run.
3. **Combine after the join, in one step.** The step after the join reads the three results and builds what the process needs.
4. **A failure in one branch is a failure of the whole.** The join does not continue with two results out of three. An answer such as "no history found" is an outcome of the branch, not a failure. See [Tell failure from rejection](fail-and-reject.md).
5. **Parallel is for steps that wait.** Calls to other systems, events and people's tasks overlap. Steps that only compute gain nothing from being drawn side by side.

## In the workflow

**With fixed branches in a flowchart:**

1. Draw one connection per branch from the step before the split.
2. Capture each branch's result in a variable of its own: "credit result", "claims history", "address result".
3. Connect every branch to the step that needs all results. That step waits for every incoming path that is still under way. A path that was not taken, because a decision before it went another way, does not hold the join up.
4. Do not connect a path back into the middle of another branch. Join once, at the step that needs everything.

**With the Parallel activity:** add **Parallel**, give each branch a name and one activity (a sequence when the branch has several steps). Parallel completes with Done when every branch has completed. Use it when the parallel part is one closed block inside a larger sequence.

**Validation tells you about shared writes.** When branches write the same variable, the draft shows a warning that names the variable and the steps that write it. The workflow can still be published. Treat the warning as a defect and resolve it in one of three ways: put the writes on one path, give each branch its own variable, or write once after the join. After a run, the **Variables** tab of the run shows the write history of each variable and the writes that overwrote another branch.

**When one branch may be skipped:** decide inside the branch and let it complete with an empty result. Do not leave the branch out of the join on some days.

**When the case decides which branches run:** use **Switch** in the MatchAny mode. Every case that matches runs, and the Switch continues when all of them have completed.

**For many items of the same kind**, such as every policy in a renewal batch, do not draw branches. Use **Bulk Dispatch Workflows**: one run per item, with a fixed number in progress at the same time. See [Run a job over many items](process-many-items.md).

**A deadline next to a wait** is also two paths that leave one step, but they do not join. See [Act when something takes too long](deadlines.md).

## Provided by the .NET engineer

Nothing is needed for the pattern itself. These decide whether it works well:

| What | Why |
|---|---|
| Connector activities that are safe to run next to each other: no shared state, one result per call | So three calls to three systems can overlap |
| Connector activities that declare they are safe to run in the background (`[BackgroundExecutionSafe]`), with that placement set on the steps whose calls must overlap | So a slow call in one branch does not hold up the other branches |
| Activities that return their result and do not write workflow variables themselves | So the process engineer decides where each result goes, and the validation sees every write |
| A limit per connection on calls at the same time, where the other system needs one | So parallel branches and parallel runs do not overload it |
| For a counter or a balance that several branches must update: one activity that does the update in the owning system | So no update is lost. A workflow variable is not the place for a shared total |

An engineer can mark an activity type so that a write based on an outdated read faults instead of applying. This is a setting on the activity type, not something the process engineer selects. Prefer a design in which branches do not share variables.

Signs that something is missing:

- A branch calls an activity only to wait for another branch.
- A script after the join repairs a variable that two branches wrote.
- Parallel branches are drawn and the calls still take the sum of their durations.

## Elsa 4 capabilities used

- **Flowchart paths**: several connections from one step start several paths.
- **Implicit join**: a step with several incoming connections waits for the paths that can still arrive. There is no separate join step.
- **Parallel**: named branches that start together; Done when all have completed; a faulted branch faults the Parallel.
- **Switch** in the MatchAny mode: every matching case runs; the Switch waits for all of them.
- **Variable write order**: one run never applies two writes at the same moment; among writes without a defined order the last committed one wins; draft validation reports them.
- **Variable write history**: per run, the writes to each variable in commit order, the winning write, and the writes that overwrote a concurrent branch.
- **Send HTTP Request** runs its call outside the run's own turn, so calls in parallel branches overlap.
- **Bulk Dispatch Workflows**, for a list of items. See [Run a job over many items](process-many-items.md).

Parallel branches are scheduled together and each makes progress when it has something to do. They are not threads.

## Signs it is going wrong

- A result that is right in most runs and wrong in some, with no failure reported.
- A variable named "result" that three branches write.
- A join that never continues because one of its branches waits for something that does not come.
- Branches that pass values to each other through variables.
- A diagram with twenty parallel branches, one per item.

## Checks

- [ ] No branch reads a variable that another branch of the same split writes.
- [ ] No two branches write the same variable; the draft shows no warning about writes without a defined order, and a run shows no overwritten write.
- [ ] Every branch of a split reaches the same join, or ends on purpose.
- [ ] The results are combined in one step after the join.
- [ ] A business answer of a branch is an outcome or a result, not a fault.
- [ ] No split has one branch per item of a list.
