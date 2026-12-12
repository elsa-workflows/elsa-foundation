# Undo partial work

## Problem

A process writes to more than one system, and the systems do not share a transaction. For example, it registers the policyholder, then the policy, then the first premium invoice. The third write fails. The first two writes stay in place and belong to nothing.

If you have no plan for this, the run ends in a failure with the message "manual intervention required". Somebody must find what the run wrote and remove it by hand.

## What Elsa 4 does for you

- A step that fails raises a [fault](../glossary.md#fault). The [incident strategy](../glossary.md#incident-strategy) of the workflow decides what happens to the run.
- The run history shows which steps completed before the failure.
- Each step has an [operation key](../glossary.md#operation-key). The key stays the same when the host repeats the step. So a write activity can tell a repeat from a new write.

Elsa does not undo anything for you. Writes that completed before the failure stay in place until a step undoes them. If you cancel a run, that also does not undo anything.

## Practice

**Put writes that belong together in a compensation scope. Give each write the activity that undoes it.**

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

The scope runs its steps in order. If a step fails, the scope runs the undo of each completed step, newest first. It then ends with the outcome **Compensated**. If all steps complete, it ends with **Done**.

| The situation | Use |
|---|---|
| A later step fails, and the completed writes must be removed | The scope undoes them and ends with **Compensated** |
| The business decides to roll back without a failure. For example, the applicant withdraws | **Compensate** |
| The work must not be undone any more. For example, the customer already has the information | **Confirm** |
| The rest of the workflow cannot continue after an undo | "Fault after compensation" on the scope |

## Why

- **An undo that you draw by hand exists only on the paths that somebody thought of.** It is missing on the other paths.
- **A scope undoes exactly what completed.** Nobody must read a fault message to know what the run wrote.
- **Newest first keeps the systems consistent.** For example, the scope cancels a policy before it removes its policyholder.
- **A repair by hand is slow, and people make mistakes in it.** It also needs a person who knows each system that the process changed.

## Rules

1. **Design a write and its undo together.** A write activity without an undo can only be the last step of a scope.
2. **Order the steps so that the step that is hardest to undo comes last.** Put work that nobody can undo, such as a letter that you send, after all steps that can fail.
3. **"Compensated" is a business path.** Decide what the customer and the organisation get to know when the scope rolled back a registration. Draw it. This is the one place where you draw a failure. See [Tell failure from rejection](fail-and-reject.md).
4. **A sub-process that writes undoes its own writes.** A scope does not undo work inside a reusable activity that it calls. So that activity needs its own scope. See [Build a process from sub-processes](compose.md).
5. **Writes and undos use the operation key.** A repeat after a crash or a retry must not write twice. See [Survive a repeated request](repeat-safely.md).

## In the workflow

1. Find the writes that must all happen or must all not happen. They form one scope.
2. Add a **Compensation Scope**. Open its steps.
3. Add each write as a step, in the order that they must run.
4. For each step, add the compensation: the activity that undoes it. Leave it empty only for the last step, or for a step with nothing to undo.
5. Bind the input of the compensation to the result of its step. Then it gets what it needs from its step, for example the registration number to cancel. If the scope runs in a loop, do not keep that value in a workflow variable.
6. Connect the two outcomes of the scope, **Done** and **Compensated**.
7. Decide how the scope ends after an undo. By default, it ends with Compensated, and the workflow continues on that path. If the rest of the workflow cannot continue in a useful way, turn on "fault after compensation". The incident strategy of the workflow then applies.
8. When the work must not be undone any more, use **Confirm**. Later failures then do not change the confirmed steps.
9. When the business decides to roll back without a failure, use **Compensate**.

Do not draw undo paths by hand after single failures.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| An undo activity for each activity that writes to another system | Undo activity | A write activity exists without an undo activity. Or a failure message asks for manual intervention |
| Writes and undos that use the operation key from the host | Activity | A repeat after a crash or a retry writes twice |
| An undo that works if the write happened or not | Undo activity | An undo activity fails when it has nothing to undo |
| A fault with the category `outcome-unknown`, when a call timed out and the activity cannot know if the write happened | Activity | The workflow treats a write with an uncertain result as not done, and leaves it in place |
| A result on the write activity that contains what the undo needs | Activity | You cannot bind the undo to the result of its step |
| The other system applies a write a maximum of once for each operation key. It undoes the write for that key. It refuses a late write when the undo is already there | Agreement | A workflow uses a scope for a system, but the owner of that system did not agree to this |

When you ask for a write activity, ask for its undo at the same time. Say what the undo needs from the result of the write. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: ordered steps, each with an optional compensation that it runs newest first. Its outcomes are Done and Compensated. It retries a compensation that fails, with an optional wait between retries. *Not yet run by the default host.*
- **[Compensate](../reference/activities/compensation/compensate.md)**: rolls back the scope on a business decision. *Not yet run by the default host.*
- **[Confirm](../reference/activities/compensation/confirm.md)**: later failures do not undo the completed steps. *Not yet run by the default host.*
- **Operation keys**: a key on an activity. It stays the same for each repeat of the same step.
- **Compensation incidents and operator actions**: when a compensation fails again and again, the scope waits. An operator can retry it, resolve it or abandon the recovery. *Not yet run by the default host.*

A compensation scope does not undo across the boundary of a reusable activity or across workflows. If you cancel a run, the host does not run compensations.

## Checks

- [ ] Each group of writes that must all succeed or all fail is in one compensation scope.
- [ ] Each step except the last has a compensation, or its description says why it has none.
- [ ] The two outcomes of each scope are connected.
- [ ] The Compensated path goes to a step with a business name.
- [ ] Nobody draws an undo by hand outside a scope.
- [ ] No two writes in a row each have their own failure path.
- [ ] Each reusable activity that writes has its own scope.
- [ ] No step that nobody can undo comes before a step that can fail.
- [ ] No Fault message asks for manual intervention to remove written data.
