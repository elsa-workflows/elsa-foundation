# Build a process from sub-processes

## Problem

A process is too large for one diagram. For example, "Change a policy" contains "Check change is allowed", "Calculate new premium" and "Register change". Each of those parts has steps of its own.

A split helps only when each part has a meaning for the business. Often a part is cut by technique instead: "Run the query", "Transform the message", "Report the fault". Then the top diagram shows technical steps. Each part takes and returns the full message. Nobody can say what a part promises.

## What Elsa 4 does for you

- A [reusable activity](../glossary.md#reusable-activity) is one step in the toolbox. It has declared inputs, outputs and [outcomes](../glossary.md#outcome). The host checks them when you publish the workflow.
- The body of a reusable activity is a closed scope. The body sees its own inputs, variables and step results. It does not see those of the workflow that uses it.
- A reusable activity runs inside the run of its caller. In the run history, it is one step. You can open that step to see the steps inside it.
- A published workflow keeps the exact version of each reusable activity that it was published with. A new version of the reusable activity changes no caller.
- The host refuses to publish a breaking change to a reusable activity without a new major version.
- **Dispatch Workflow** starts another workflow as its own run. Publication of the caller checks the inputs that the step gives against the inputs of a target picked from the list.

The host does not decide where to cut a process. A part that is cut by technique runs as well as a part that is cut by business meaning.

## Practice

**A sub-process is a reusable activity with a business name, typed inputs, typed outputs and declared outcomes. It takes what it needs and returns what it produces. Use a separate workflow only for one of four reasons.**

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
| Is a part of this process and ends with it | A **reusable activity** | The same run and history, outcomes as paths, and the incident strategy of the caller |
| Needs its own run: its own trigger, its own life after the caller ends, another owner, or one run for each item of a list | A separate workflow, started with **Dispatch Workflow** | Its own run, history and incident strategy. The outputs come back when the caller waits |
| Must report a result to the caller, whatever happens inside it | An outer workflow that dispatches the inner process and waits for it | The outer workflow reports each end of the inner run, faults included |
| Is one of some variants, and the run chooses the variant | A **Switch** with one **Dispatch Workflow** for each variant | You pick each target from the list. The host checks and pins each target when you publish the caller |
| Continues after the caller has its answer | **Dispatch Workflow** without a wait | The caller answers immediately. The work continues |

## Why

- **A business name makes the top diagram easy to read.** A domain expert can read "Check change is allowed" and say if the process is correct. "Run the query" tells them nothing.
- **A contract lets the owner replace a part.** Callers depend only on the name, inputs, outputs and outcomes. So the owner can change all that is behind them.
- **Narrow inputs and outputs make dependencies visible.** A part that takes the full message depends on all of it. The part breaks when a field changes that it never used.
- **Each level costs the reader a click.** A level without a business meaning only hides the step that does the work.
- **A separate run has a price.** It has its own history, its own incident strategy and its own ways to fail. Pay that price only when you need what it gives.

## Rules

1. **A reusable activity is a business sub-process.** A technical step, such as a call, a mapping or a lookup, is an activity from the [platform team](../glossary.md#platform-team). See [Call another system](call-a-system.md) and [Extending the toolbox](extending-the-toolbox.md).
2. **Its contract is its name, inputs, outputs and outcomes.** A reader of the calling diagram needs nothing more. Outcomes are business answers. See [Tell failure from rejection](fail-and-reject.md).
3. **Give values, not the full message.** Each input is one typed value that the sub-process uses. Each output is one typed value that it produces. See [Keep process context through the steps](carry-context.md).
4. **Each level adds a business meaning.** A reusable activity that only gives its inputs to one other step is a level too many.
5. **Use a separate workflow only for one of four reasons.**
   - The work needs its own run.
   - The caller must report a result, whatever happens inside. See [Report the result to whoever started the process](notify-the-caller.md).
   - The run chooses a variant. See [Vary behaviour per product or party](vary-per-product.md).
   - The caller answers first and the work continues. See [Offer a process over HTTP](expose-http-api.md).

   In all other cases, use a reusable activity.
6. **Change a contract only with a new major version.** Callers depend on the contract of a reusable activity or of a dispatched workflow. They do not depend on what is inside it. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## In the workflow

**Build the reusable activity:**

1. Name it after the business step, as a verb and an object: "Check change is allowed".
2. Declare its inputs and outputs with their types. Declare one outcome for each business answer.
3. Build the body. The body reads its own inputs, its own variables and the results of its own steps.
4. Set each declared output in one way only. Use a **Set Output** step, or map the output to a variable of the body. Do not use both for the same output.
5. End each business path with **Complete** and the outcome for that path.
6. Do not start the body with a trigger. A trigger belongs to a workflow.
7. Do not end the calling workflow from inside the body. Complete with an outcome. The caller then chooses the path.
8. Publish it with a version number. A change that breaks callers needs a new major version. Examples are a removed input or a new outcome.

**Use it:**

1. Add it from the toolbox.
2. Bind each input to one value.
3. Connect each outcome.
4. Keep an output in a typed variable only when a later step needs it.

**Dispatch a separate workflow:**

1. Add **Dispatch Workflow**. Pick the workflow from the list.
2. Give the inputs that the workflow declares. The host refuses a name that the workflow does not declare.
3. If the caller needs the result, turn on **Wait For Completion**. The step then ends with **Completed**, **Faulted** or **Cancelled**. A start that fails faults the step. After Completed, its output contains the outputs of the other workflow by name.
4. If the caller only starts the work, turn it off. The step then ends with **Dispatched**. It returns the id of the run that it started.
5. Connect each outcome that you can get.
6. Connect Faulted and Cancelled to a **Fault** with a code and a category. Do not do this if this workflow is the boundary where the business acts on a failure.
7. For a small number of variants, use a **Switch** with one Dispatch Workflow for each variant. Pick each target from the list.

**Upgrade:**

1. A published workflow keeps the version of each reusable activity that it was published with. To move callers, open the activity definition upgrades.
2. Select the activities or workflows. Review the plan. Apply the plan one stage at a time. The plan orders the work from the innermost activity outward. It changes drafts only.
3. Publish each changed workflow. Runs that started before continue on the version that they started with.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| An activity for each technical step that the sub-processes need: a call, a mapping, a lookup | Activity | A reusable activity has a technical name, a fixed technical input and output, no business decision and many callers |
| A setting for a value that each caller gives in the same way | Setting | Callers give the same constant to a reusable activity each time |
| Named types for the values that cross a boundary | Activity | Inputs and outputs have the type "object" because no named type exists |
| Reusable activities turned on in the host, to build them and to run them | Host setting | Workflow engineers cannot build, publish or upgrade sub-processes |
| A list of the published workflows and the version of each reusable activity that they use | Report | Nobody knows which callers run which version of a sub-process |

When you ask for an activity to replace a technical reusable activity, give its business name, inputs, result and outcomes. Also name the workflows that call the reusable activity today. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **Activity definitions**: reusable activities drawn as a graph. Each declares its inputs, outputs and outcomes. A published version does not change.
- **[Complete](../reference/activities/runtime/complete.md)** and **[Set Output](../reference/activities/primitives/set-output.md)**: end a body with an outcome and set its outputs. A body is a closed scope for values.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: starts a workflow as its own run, with or without a wait. Its outcomes are Dispatched, Completed, Faulted and Cancelled. A start that fails faults the step.
- **Dispatch target pinning**: a caller keeps the version of a target picked from the list that was published with the caller, until you publish the caller again. *Not yet run by the default host.*
- **Version pinning and upgrade plans**: callers stay on the version that they were published with until a reviewed plan moves them.
- **Run history**: a reusable activity is one step in the run. You can open it to see the steps inside it.

## Checks

- [ ] Each reusable activity has a business name.
- [ ] Each input and output of a reusable activity has a type more specific than "object".
- [ ] Each reusable activity declares its outcomes.
- [ ] No reusable activity exists only to contain one technical step.
- [ ] No reusable activity gets the same constant from each caller.
- [ ] No input or output of a reusable activity contains the full request where the step uses only a few values.
- [ ] No caller opens the result of a reusable activity through some levels before it uses it.
- [ ] Each declared output is set on each path that completes.
- [ ] No declared output is set both by Set Output and by a mapped variable.
- [ ] The caller connects each outcome of each reusable activity.
- [ ] Each outcome that the wait setting of the step can give is connected.
- [ ] The description of each Dispatch Workflow step names which of the four reasons applies.
- [ ] Each level of nesting has a name that a domain expert knows.
- [ ] No reusable activity only gives its inputs to one other step.
- [ ] No draft that an upgrade plan changed stays unpublished.
