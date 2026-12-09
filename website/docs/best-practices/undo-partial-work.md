---
id: undo-partial-work
title: Undo partial work
principles: [failure-and-rejection-differ, diagram-is-the-procedure]
capabilities: [compensation-scope, compensate, confirm, operation-key, incidents]
evidence: field
---

# Undo partial work

## Problem

A process writes to several systems that do not share a transaction: it registers the policyholder, then the policy, then the first premium invoice. The third write fails. The first two are in place and belong to nothing.

Without a plan for this, the run ends in a failure whose message says "manual intervention required", and someone has to work out what was written and remove it by hand.

## Practice

**Put writes that belong together in a compensation scope, and give every write the activity that undoes it.**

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

The scope runs its steps in order. If a step fails, the scope runs the undo of each completed step, newest first, and ends with the outcome **Compensated**. If all steps complete it ends with **Done**.

Four rules follow:

1. **A write and its undo are designed together.** A write activity without an undo can only be the last step of a scope.
2. **Order the steps so that the hardest to undo comes last.** What cannot be undone at all, such as sending a letter, comes after everything that can fail.
3. **"Compensated" is a business path.** Decide what the customer and the organisation are told when a registration was rolled back, and draw it.
4. **A sub-process that writes undoes its own writes.** A scope does not undo work inside a reusable activity it calls, so that activity needs its own scope.

## In the workflow

1. Find the writes that must all happen or all not happen. They form one scope.
2. Add a **Compensation Scope** and open its steps. Add each write as a step, in the order they must run.
3. For each step, add the compensation: the activity that undoes it. Leave it empty only for the last step, or for a step with nothing to undo.
4. Give the compensation what it needs from its step by binding its input to the step's result, for example the registration number to cancel. Do not carry it in a workflow variable when the scope runs in a loop.
5. Connect both outcomes of the scope, **Done** and **Compensated**.
6. Decide how the scope ends after undoing. By default it ends with Compensated and the workflow continues on that path. Turn on "fault after compensation" when the rest of the workflow cannot sensibly continue; the workflow's incident strategy then applies.
7. When the work must not be undone any more, for example once the customer has been informed, use **Confirm**. Later failures then leave the confirmed steps alone.
8. When the business decides to roll back without a failure, for example the applicant withdraws, use **Compensate**.

Do not draw undo paths by hand after individual failures. A hand-drawn undo exists on the paths someone thought of and is missing on the others.

## Provided by the .NET engineer

| What | Why |
|---|---|
| An undo activity for every activity that writes to another system | So the write can be a step with a compensation |
| Writes and undos that use the operation key the engine gives them | So a repeat after a crash or a retry does not write twice |
| An undo that works whether or not the write happened | So a write with an uncertain outcome can still be settled |
| A fault with the category `outcome-unknown` when a call timed out and the activity cannot tell whether the write happened | So the scope treats the step as possibly done and settles it |
| A result on the write activity that carries what the undo needs | So the process engineer can bind it |

The system on the other side has duties too. It applies a write at most once per operation key, undoes it for that key when it exists, and refuses a late write whose undo has already arrived. Agree this with the owner of that system before relying on a scope.

Signs that something is missing:

- A write activity exists without an undo activity.
- A failure message asks for manual intervention.
- An undo activity fails when there is nothing to undo.

## Elsa 4 capabilities used

- **Compensation Scope**: ordered steps, each with an optional compensation; undo newest first; the outcomes Done and Compensated; automatic retries of a failing compensation, with an optional wait between attempts.
- **Compensate** and **Confirm**.
- **Operation keys** on activities, stable across repeats of the same step.
- **Incidents and operator actions**: when a compensation keeps failing, the scope waits and an operator can retry it, resolve it or abandon the recovery.

A compensation scope does not undo across the boundary of a reusable activity or across workflows, and cancelling a run does not run compensations.

## Signs it is going wrong

- Several writes in a row, each followed by its own failure handling.
- An undo that is drawn on one failure path and absent on the next.
- A process that leaves records behind in one system when another system refuses.
- A step that cannot be undone placed before steps that can fail.

## Checks

- [ ] Every group of writes that must succeed or fail together is in one compensation scope.
- [ ] Every step except the last has a compensation, or a stated reason why it has none.
- [ ] Both outcomes of every scope are connected.
- [ ] No undo is drawn by hand outside a scope.
- [ ] Every reusable activity that writes has its own scope.
- [ ] Steps that cannot be undone come last.
