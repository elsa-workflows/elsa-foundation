# Build a process from sub-processes

## Problem

A process is too large for one diagram. "Handle a policy change" contains "check that the change is allowed", "calculate the new premium" and "register the change". Each of those has steps of its own.

Splitting helps only when each part means something to the business. Parts are often cut by technique instead: "run the query", "transform the message", "report the error". Then the top diagram shows technical steps, every part takes and returns the whole message, and nobody can say what a part promises.

## What you get without doing anything

- A [reusable activity](../glossary.md#reusable-activity) is one step in the toolbox, with declared inputs, outputs and [outcomes](../glossary.md#outcome), checked when the workflow is published.
- The body of a reusable activity is a closed scope. It sees its own inputs, variables and step results, and not those of the workflow that uses it.
- A reusable activity runs inside the run of its caller. In the run history it is one step that can be opened to see the steps inside it.
- A published workflow keeps the exact version of each reusable activity it was published with. Publishing a new version changes no caller.
- Publishing a reusable activity refuses a breaking change without a new major version.
- **Dispatch Workflow** starts another workflow as its own run. It checks the inputs it passes against what that workflow declares, and limits how deep dispatches may nest.

The engine does not decide where a process is cut. A part cut by technique runs just as well as a part cut by business meaning.

## Practice

**A sub-process is a reusable activity with a business name, typed inputs, typed outputs and declared outcomes. It takes what it needs and returns what it produces. A separate workflow is used only for one of four reasons.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive policy change] --> B[Check change is allowed]
    B -->|Allowed| C[Calculate new premium]
    B -->|Not allowed| D[Inform policyholder]
    C --> E[Register change]
```

| The work | Use | What you get |
|---|---|---|
| Is a part of this process and ends with it | A **reusable activity** | The same run and history, outcomes as paths, the caller's incident strategy |
| Needs its own run: its own trigger, its own life after the caller ends, another owner, or one run per item of a list | A separate workflow, started with **Dispatch Workflow** | Its own run, history and incident strategy; outputs come back when the caller waits |
| Must report a result to the caller whatever happens inside it | An outer workflow that dispatches the inner process and waits for it | The outer workflow reports every ending of the inner run, faults included |
| Is one of several variants, chosen at run time | A **Switch** with one **Dispatch Workflow** per variant | Each target is picked from the list, checked and pinned when the caller is published |
| Continues after the caller has been answered | **Dispatch Workflow** without waiting | The caller answers at once; the work runs on |

## Why

- **A business name makes the top diagram readable.** A domain expert can read "Check change is allowed" and say whether the process is right. "Run the query" says nothing to them.
- **A contract makes a part replaceable.** When callers depend only on the name, inputs, outputs and outcomes, the owner can change everything behind them.
- **Narrow inputs and outputs make dependencies visible.** A part that takes the whole message depends on all of it. It breaks when a field it never used changes.
- **Every level costs the reader a click.** A level that adds no business meaning only hides the step that does the work.
- **A separate run has a price.** It has its own history, its own incident strategy and its own ways to fail. Pay that price only when you need what it gives.

## Rules

1. **A reusable activity is a business sub-process.** A technical step, such as a call, a mapping or a lookup, is an activity that the [platform team](../glossary.md#platform-team) provides. See [Call another system](call-a-system.md) and [Extending the toolbox](extending-the-toolbox.md).
2. **Its contract is its name, inputs, outputs and outcomes.** A reader of the calling diagram needs nothing else. Outcomes are business answers; see [Tell failure from rejection](fail-and-reject.md).
3. **Pass values, not the whole message.** Each input is one typed value the sub-process uses. Each output is one typed value it produces. See [Keep process context through the steps](carry-context.md).
4. **Every level adds a business meaning.** A reusable activity that only passes its inputs on to one other step is a level too many.
5. **Use a separate workflow only for one of four reasons.** The work needs its own run. The caller must report a result whatever happens inside; see [Report the result to whoever started the process](notify-the-caller.md). A variant is chosen at run time; see [Vary behaviour per product or party](vary-per-product.md). The caller answers first and the work continues; see [Offer a process over HTTP](expose-http-api.md). Otherwise use a reusable activity.
6. **Change a contract only with a new major version.** Callers depend on the contract of a reusable activity or of a dispatched workflow, not on what is inside it. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## In the workflow

**Build the reusable activity:**

1. Name it after the business step, as a verb and an object: "Check change is allowed".
2. Declare its inputs and outputs with their types. Declare one outcome per business answer.
3. Build the body. The body reads its own inputs, its own variables and the results of its own steps.
4. Set each declared output in one way: with a **Set Output** step, or by mapping the output to a variable of the body. Not both for the same output.
5. End each business path with **Complete** and the outcome for that path.
6. Do not start the body with a trigger. A trigger belongs to a workflow.
7. Do not end the calling workflow from inside the body. Complete with an outcome and let the caller route it.
8. Publish it with a version number. A change that breaks callers, such as a removed input or a new outcome, needs a new major version.

**Use it:**

1. Add it from the toolbox and bind each input to one value.
2. Connect every outcome.
3. Capture an output into a typed variable only when a later step needs it.

**Dispatch a separate workflow:**

1. Add **Dispatch Workflow** and pick the workflow from the list. Pass the inputs it declares; a name it does not declare is refused.
2. Turn on **Wait for completion** when the caller needs the result. The step then ends with **Completed**, **Faulted**, **Cancelled** or **DispatchFailed**. After Completed, its output holds the outputs of the other workflow by name.
3. Leave it off when the caller only starts the work. The step then ends with **Dispatched** and returns the id of the run it started.
4. Connect every outcome you can get. Connect Faulted, Cancelled and DispatchFailed to a **Fault** with a code and a category, unless this workflow is the boundary where the business acts on a failure.
5. For a few variants, use a **Switch** with one Dispatch Workflow per variant, and pick each target from the list.

**Upgrade:**

1. A published workflow keeps the version of each reusable activity it was published with. To move callers, open the activity definition upgrades.
2. Select the activities or workflows, review the plan and apply it one stage at a time. The plan orders the work from the innermost activity outward and changes drafts only.
3. Publish each changed workflow. Runs that are under way finish on the version they started with.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| An activity for every technical step the sub-processes need: a call, a mapping, a lookup | Activity | A reusable activity has a technical name, a fixed technical input and output, no business decision and many callers |
| A setting for a value that every caller passes the same way | Setting | Callers pass the same constant into a reusable activity every time |
| Named types for the values that cross a boundary | Activity | Inputs and outputs are typed as "object" because no named type exists |
| Reusable activities enabled in the host, for authoring and for running | Host setting | Workflow engineers cannot build, publish or upgrade sub-processes |
| A list of which published workflows use which version of each reusable activity | Report | Nobody knows which callers run which version of a sub-process |

When you ask for an activity to replace a technical reusable activity, give its business name, inputs, result and outcomes, and the workflows that call the reusable activity today. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **Activity definitions**: reusable activities drawn as a graph, with declared inputs, outputs and outcomes, and published versions that do not change.
- **[Complete](../reference/activities/runtime/complete.md)** and **Set Output**: end a body with an outcome and set its outputs; a body is a closed scope for values.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: starts a workflow as its own run, with or without waiting. Its outcomes are Dispatched, Completed, Faulted, Cancelled and DispatchFailed. Dispatches may nest 32 deep unless the host sets another limit.
- **Version pinning and upgrade plans**: callers stay on the version they were published with until a reviewed plan moves them.
- **Run history**: a reusable activity is one step in the run that can be opened to see the steps inside it.

## Checks

- [ ] Every reusable activity has a business name.
- [ ] Every input and output of a reusable activity has a type more specific than "object".
- [ ] Every reusable activity declares its outcomes.
- [ ] No reusable activity exists only to wrap one technical step.
- [ ] No reusable activity receives the same constant from every caller.
- [ ] No input or output of a reusable activity carries the whole request where a few values are used.
- [ ] No caller unwraps the result of a reusable activity through several levels before it uses it.
- [ ] Every declared output is set on every path that completes.
- [ ] No declared output is set both by Set Output and by a mapped variable.
- [ ] Every outcome of every reusable activity is connected by its caller.
- [ ] Every outcome that the step's wait setting can give is connected.
- [ ] Every Dispatch Workflow's description names which of the four reasons applies.
- [ ] Every level of nesting has a name a domain expert recognises.
- [ ] No reusable activity only passes its inputs on to one other step.
- [ ] No draft that an upgrade plan changed is left unpublished.
