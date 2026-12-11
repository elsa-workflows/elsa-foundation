# Undo partial work

## Problem

A process writes to several systems that do not share a transaction. It registers the policyholder, then the policy, then the first premium invoice. The third write fails. The first two are in place and belong to nothing.

Without a plan for this, the run ends in a failure whose message says "manual intervention required". Someone has to work out what was written and remove it by hand.

## What you get without doing anything

- A step that fails raises a [fault](../glossary.md#fault), and the workflow's [incident strategy](../glossary.md#incident-strategy) decides what happens to the run.
- The run history shows which steps completed before the failure.
- Every step has an [operation key](../glossary.md#operation-key) that stays the same when the step is repeated, so a write activity can tell a repeat from a new write.

Nothing is undone for you. Writes that completed before the failure stay in place until a step undoes them. Cancelling a run does not undo anything either.

## Practice

**Put writes that belong together in a compensation scope, and give every write the activity that undoes it.**

For example, in an insurance company:

```mermaid
flowchart TB
    subgraph S[Compensation scope: register new policy]
        direction TB
        A["1. Register policyholder<br/>undo: remove policyholder"]
        B["2. Register policy<br/>undo: cancel policy"]
        C["3. Create first invoice<br/>undo: none"]
        A --> B --> C
    end
    S -->|Done| D[Confirm to applicant]
    S -->|Compensated| E[Report: registration not completed]
```

The scope runs its steps in order. If a step fails, the scope runs the undo of each completed step, newest first, and ends with the outcome **Compensated**. If all steps complete, it ends with **Done**.

| The situation | Use |
|---|---|
| A later step fails and the completed writes must be removed | The scope undoes them and ends with **Compensated** |
| The business decides to roll back without a failure, for example the applicant withdraws | **Compensate** |
| The work must not be undone any more, for example once the customer has been informed | **Confirm** |
| The rest of the workflow cannot continue after an undo | "Fault after compensation" on the scope |

## Why

- **A hand-drawn undo exists only on the paths someone thought of.** It is missing on the others.
- **A scope undoes exactly what completed.** Nobody has to work out from a fault message what was written.
- **Newest first keeps the systems consistent.** For example, a policy is cancelled before its policyholder is removed.
- **A repair by hand is slow and error-prone.** It also needs someone who knows every system the process touched.

## Rules

1. **A write and its undo are designed together.** A write activity without an undo can only be the last step of a scope.
2. **Order the steps so that the hardest to undo comes last.** What cannot be undone at all, such as sending a letter, comes after everything that can fail.
3. **"Compensated" is a business path.** Decide what the customer and the organisation are told when a registration was rolled back, and draw it. This is the one place where a failure is drawn. See [Tell failure from rejection](fail-and-reject.md).
4. **A sub-process that writes undoes its own writes.** A scope does not undo work inside a reusable activity it calls, so that activity needs its own scope. See [Build a process from sub-processes](compose.md).
5. **Writes and undos use the operation key.** A repeat after a crash or a retry must not write twice. See [Survive a repeated request](repeat-safely.md).

## In the workflow

1. Find the writes that must all happen or all not happen. They form one scope.
2. Add a **Compensation Scope** and open its steps. Add each write as a step, in the order they must run.
3. For each step, add the compensation: the activity that undoes it. Leave it empty only for the last step, or for a step with nothing to undo.
4. Give the compensation what it needs from its step by binding its input to the step's result, for example the registration number to cancel. Do not carry it in a workflow variable when the scope runs in a loop.
5. Connect both outcomes of the scope, **Done** and **Compensated**.
6. Decide how the scope ends after undoing. By default it ends with Compensated and the workflow continues on that path. Turn on "fault after compensation" when the rest of the workflow cannot sensibly continue; the workflow's incident strategy then applies.
7. When the work must not be undone any more, use **Confirm**. Later failures then leave the confirmed steps alone.
8. When the business decides to roll back without a failure, use **Compensate**.

Do not draw undo paths by hand after individual failures.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| An undo activity for every activity that writes to another system | Undo activity | A write activity exists without an undo activity, or a failure message asks for manual intervention |
| Writes and undos that use the operation key the engine gives them | Activity | A repeat after a crash or a retry writes twice |
| An undo that works whether or not the write happened | Undo activity | An undo activity fails when there is nothing to undo |
| A fault with the category `outcome-unknown` when a call timed out and the activity cannot tell whether the write happened | Activity | A write with an uncertain result is treated as not done, and is left in place |
| A result on the write activity that carries what the undo needs | Activity | The undo cannot be bound to the result of its step |
| The other system applies a write at most once per operation key, undoes it for that key, and refuses a late write whose undo has already arrived | Agreement | A scope is relied on for a system whose owner has not agreed to this |

When you ask for a write activity, ask for its undo at the same time. Say what the undo needs from the result of the write. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: ordered steps, each with an optional compensation; undo newest first; the outcomes Done and Compensated; automatic retries of a failing compensation, with an optional wait between attempts. *Not yet run by the default host.*
- **[Compensate](../reference/activities/compensation/compensate.md)**: rolls back the scope on a business decision. *Not yet run by the default host.*
- **[Confirm](../reference/activities/compensation/confirm.md)**: keeps the completed steps from being undone by later failures. *Not yet run by the default host.*
- **Operation keys**: on activities, stable across repeats of the same step.
- **Compensation incidents and operator actions**: when a compensation keeps failing, the scope waits and an operator can retry it, resolve it or abandon the recovery. *Not yet run by the default host.*

A compensation scope does not undo across the boundary of a reusable activity or across workflows. Cancelling a run does not run compensations.

## Checks

- [ ] Every group of writes that must succeed or fail together is in one compensation scope.
- [ ] Every step except the last has a compensation, or its description says why it has none.
- [ ] Both outcomes of every scope are connected.
- [ ] The Compensated path leads to a step with a business name.
- [ ] No undo is drawn by hand outside a scope.
- [ ] No two writes in a row each have their own failure path.
- [ ] Every reusable activity that writes has its own scope.
- [ ] No step that cannot be undone comes before a step that can fail.
- [ ] No Fault message asks for manual intervention to remove written data.
