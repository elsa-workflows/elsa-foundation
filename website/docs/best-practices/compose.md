---
id: compose
title: Build a process from sub-processes
principles: [activity-is-a-technical-capability, diagram-is-the-procedure, pass-data-narrowly]
capabilities: [activity-definitions, outcomes, complete, set-output, dispatch-workflow, activity-versions, upgrade-plans]
evidence: field
---

# Build a process from sub-processes

## Problem

A process is too large for one diagram. "Handle a policy change" contains "check that the change is allowed", "calculate the new premium" and "register the change", and each of those has steps of its own.

Splitting helps only when each part means something to the business. When parts are cut by technique ("run the query", "transform the message", "report the error"), the top diagram shows technical steps, every part takes and returns the whole message, and nobody can say what a part promises.

## Practice

**A sub-process is a reusable activity with a business name, typed inputs, typed outputs and declared outcomes. It takes what it needs and returns what it produces.**

```mermaid
flowchart LR
    A[Receive policy change] --> B[Check change is allowed]
    B -->|Allowed| C[Calculate new premium]
    B -->|Not allowed| D[Inform policyholder]
    C --> E[Register change]
```

"Check change is allowed" is a reusable activity. Its inputs are the policy number and the requested change. Its outcomes are "Allowed" and "Not allowed". Its output is the reason. It runs inside the run of the workflow that uses it.

Five rules follow:

1. **A reusable activity is a business sub-process.** A technical step, such as a call, a mapping or a lookup, is an activity that the .NET engineer provides. See [Call another system](call-a-system.md).
2. **Its contract is its name, inputs, outputs and outcomes.** A reader of the calling diagram needs nothing else. Outcomes are business answers; see [Tell failure from rejection](fail-and-reject.md).
3. **Pass values, not the whole message.** Each input is one typed value the sub-process uses. Each output is one typed value it produces.
4. **Every level adds a business meaning.** A reusable activity that only passes its inputs on to one other step is a level too many.
5. **Use a separate workflow only when the work needs its own run.** Otherwise use a reusable activity.

Choose between the two forms:

| The work | Use | What you get |
|---|---|---|
| Is a part of this process and ends with it | A **reusable activity** | The same run and history, outcomes as paths, the calling workflow's incident strategy |
| Has its own trigger, its own life after the caller ends, another owner, or runs once per item of a list | A separate workflow, started with **Dispatch Workflow** | Its own run, history and incident strategy; outputs come back when the caller waits |

## In the workflow

**Build the reusable activity:**

1. Name it after the business step, as a verb and an object: "Check change is allowed".
2. Declare its inputs and outputs with their types. Declare one outcome per business answer.
3. Build the body. The body reads its own inputs, its own variables and the results of its own steps. It does not see the variables of the workflow that uses it.
4. Set each declared output in one way: with a **Set Output** step, or by mapping the output to a variable of the body. Not both for the same output.
5. End each business path with **Complete** and the outcome for that path.
6. Do not start the body with a trigger and do not end the calling workflow from inside it. A trigger belongs to a workflow. Whether the process stops is the caller's decision: complete with an outcome and let the caller route it.
7. Publish it with a version number. A change that breaks callers, such as a removed input or a new outcome, needs a new major version; publishing checks this.

**Use it:**

1. Add it from the toolbox, bind each input to one value, and connect every outcome.
2. Capture an output into a typed variable only when a later step needs it.

**Dispatch a separate workflow:**

1. Add **Dispatch Workflow** and pick the workflow from the list. Pass the inputs it declares; a name it does not declare is refused.
2. Turn on **Wait for completion** when the caller needs the result. The step then ends with **Completed**, **Faulted**, **Cancelled** or **DispatchFailed**, and after Completed its output holds the outputs of the other workflow by name.
3. Leave it off when the caller only starts the work. The step then ends with **Dispatched** and returns the id of the run it started.
4. Connect every outcome you can get. Connect Faulted, Cancelled and DispatchFailed to a **Fault** with a code and a category, unless the business has a path for them.

**Upgrade:**

1. A published workflow keeps the version of each reusable activity it was published with. Publishing a new version of the activity changes no caller.
2. To move callers, open the activity definition upgrades, select the activities or workflows, review the plan and apply it one stage at a time. The plan orders the work from the innermost activity outward and changes drafts only.
3. Publish each changed workflow. Runs that are under way finish on the version they started with.

## Provided by the .NET engineer

Nothing new, if activities exist for the technical steps.

| What | Why |
|---|---|
| An activity for every technical step the sub-processes need | So no reusable activity is built to wrap a call, a mapping or a lookup |
| Named types for the values that cross a boundary | So inputs and outputs are typed and a mismatch is found when the workflow is published |
| The reusable activity features enabled in the host, for authoring and for running | So process engineers can build, publish and upgrade sub-processes |

Signs that something is missing:

- A reusable activity has a technical name, a fixed technical input and output, no business decision and many callers.
- Callers pass the same constant into a reusable activity every time.
- Inputs and outputs are typed as "object" because no named type exists.

## Elsa 4 capabilities used

- **Activity definitions**: reusable activities built as a graph, with declared inputs, outputs and outcomes, and immutable published versions.
- **Complete** and **Set Output** in the body; a body is a closed scope for values.
- **Dispatch Workflow**: wait for completion, the outcomes Dispatched, Completed, Faulted, Cancelled and DispatchFailed, the child's outputs, and a limit on how deep dispatches may nest (32 unless the host sets another).
- **Version pinning and upgrade plans**: callers stay on the version they were published with until a reviewed plan moves them.
- **Run history**: a reusable activity is one step in the run that can be opened to see the steps inside it.

A compensation scope does not undo work inside a reusable activity or in a dispatched workflow. See [Undo partial work](undo-partial-work.md).

## Signs it is going wrong

- The top diagram of a process shows steps named after techniques.
- A sub-process takes the whole request and returns the whole request with a few fields changed.
- The caller unwraps the result of a sub-process through several levels before it can use it.
- A chain of sub-processes is many levels deep and the middle levels have one step each.
- A separate workflow is dispatched for work that is a plain step of the caller.
- Nobody knows which callers run which version of a sub-process.

## Checks

- [ ] Every reusable activity has a business name, typed inputs and outputs, and declared outcomes.
- [ ] No reusable activity exists only to wrap one technical step.
- [ ] No input or output of a reusable activity carries the whole request where a few values are used.
- [ ] Every declared output is set on every path that completes, in one way.
- [ ] Every outcome of every reusable activity and every Dispatch Workflow is connected.
- [ ] Every Dispatch Workflow has a stated reason for a separate run: own trigger, own life, other owner or one run per item.
- [ ] Every level of nesting has a name a domain expert recognises.
- [ ] Callers are moved to a new version through an upgrade plan, and the changed workflows are published.
