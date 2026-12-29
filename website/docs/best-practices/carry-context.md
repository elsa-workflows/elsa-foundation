# Keep process context through the steps

## Problem

A process that goes through many steps must remember things. For example: which request this is, which policy it is about, what the process decided so far, and what it must report at the end.

The usual answer is one "context" object. A step makes it at the start. Each sub-process gets it and returns it, and each step adds something to it. After some time, it contains the request, the identifiers, the decisions, the faults and the progress. Each sub-process depends on all of it. Nobody knows which step reads which field. Two parallel paths that each change a field write over the change of the other.

## What Elsa 4 does for you

- Each run has an id. A run that **Dispatch Workflow** starts has, from the first step, the [correlation id](../glossary.md#correlation-id) that the step gives it, or else the one of the caller, if the caller has one. A start through the runtime API can give one. A run that starts on an event with a correlation id gets that id. Every other run gets one from **Set Correlation Id** or from a Run JavaScript step.
- A workflow that **Dispatch Workflow** starts gets the correlation id of the run that started it. This is not so if the step gives it another correlation id.
- Each step can read the correlation id and the id of the run through a workflow instance parameter. Inside a [reusable activity](../glossary.md#reusable-activity), the same parameter reads the run that uses the activity.
- The run history keeps which steps ran and in which order.
- If a write replaces a newer value of a variable, the host reports a lost update as a warning on the step.
- The body of a reusable activity is a closed scope. It cannot read the variables of its caller.

The host does not keep the business facts for you. Each fact that the process needs later must be a variable that a step writes.

## Practice

**Let the host keep the identity of the run. Keep the business facts in typed variables. Give each sub-process only the values that it needs. Take back only what it produces.**

For example, in an insurance company:

```mermaid
flowchart LR
    A["Receive change request<br/>keep: policy number, requested change"] --> B["Check change is allowed<br/>in: policy number, change<br/>out: reason"]
    B -->|Allowed| C["Calculate new premium<br/>in: policy number, change<br/>out: premium"]
    C --> D["Register change<br/>in: policy number, change, premium"]
```

| Kind of context | Examples | Where it lives |
|---|---|---|
| Identity of the run | The correlation id, the id of the run | In the host. Each step can read it. No step must give it to the next |
| Business facts | For example, a policy number, a requested change, a premium and a decision | In typed variables of the workflow |
| Progress and history | Which steps ran, with what result, when | In the run history. The evidence is in the system of record. See [Leave a business audit trail](audit-trail.md) |

## Why

- **A context object couples each step to each field.** A sub-process that gets the object depends on all of it. It breaks when a field changes that it never used.
- **Nobody can see who reads what.** With one object, the diagram does not show which step needs which value. With inputs and outputs, the diagram shows it.
- **Parallel paths write over each other.** Two paths change different fields of one object. Each path writes the full object.
- **The host already knows the identity and the history of the run.** A copy that you keep by hand duplicates them, and the copy can become different.

## Rules

1. **Do not give the identity of the run as data.** The host keeps the correlation id. It gives the correlation id to the workflows that the run dispatches.
2. **Use one variable with a type for each business fact.** For example, "Premium" is a variable of a money type. It is not a field in an object with the name "data".
3. **A sub-process has inputs and outputs, not access to the variables of the caller.** What it needs is an input. What it produces is an output. See [Build a process from sub-processes](compose.md).
4. **Do not keep a status object by hand.** The run history shows what ran and how it ended. If the business must read something later, a step for that purpose writes it.
5. **Keep large and sensitive values out of variables.** See [Keep large and sensitive values safe](payloads.md).

## In the workflow

1. Set the correlation id once, at the start of the process. A run that starts with a correlation id has it from the first step. If the run has none, use **Set Correlation Id** with the business key. Put it before the first step that waits or dispatches.
2. A step may need the correlation id or the id of the run. An example is a message to another system. Then read it through a workflow instance parameter. Do not copy it into a variable. Do not give it to sub-processes.
3. Declare a variable for each business fact that the process needs after the step that produces it. Give it the narrowest type that fits. Declare it on the workflow.
4. Keep the output of a step in a variable only when a later step reads it. If only the next step uses a value, bind the value from the result of the step.
5. For each reusable activity, bind each input to one value. Do not make an object to give to the activity. Do not give a variable because "it can be necessary".
6. Take back the outputs one at a time, into the variables that they belong to. Do not use a script to merge a returned object into a larger one.
7. In parallel paths, give each path its own variable. Combine the values after the paths.
8. Keep large documents out of variables. See [Keep large and sensitive values safe](payloads.md).

**In the body of a reusable activity:**

1. Read the inputs and the variables of the activity itself. Two uses of the same activity never share values.
2. Declare the working values of the body as variables of the activity.
3. Return results through the declared outputs.
4. **Set Correlation Id** inside a reusable activity sets the correlation id of the run that uses the activity. Waits that started earlier keep the correlation id that they had.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Named types for the business facts, such as a policy number, money and a period | Activity | Variables have the type "object" because Studio does not offer the correct type |
| Activities that take business values as inputs and never a "context" | Activity | An activity has one input with the name "context", "data" or "request" |
| A start request through the API that contains the reference of the caller as the correlation id | Agreement | A script at the start of each workflow makes the correlation id |

## Elsa 4 capabilities used

- **Correlation id**: **Dispatch Workflow** gives one to the run that it starts, from the step or from the caller. A start through the runtime API or an event can also give one. In a run, **[Set Correlation Id](../reference/activities/primitives/set-correlation-id.md)** or a Run JavaScript step sets it. Dispatched workflows get it unless they get another one. You can see it on the run and filter the list of runs on it.
- **Correlation id on a start through the runtime API**: the caller gives the correlation id in the start request.
- **Workflow instance parameters**: an expression declares a parameter that reads the correlation id or the id of the run. The correlation id is empty if the run has none.
- **Variables**: typed values that you declare on the workflow.
- **Container variables**: a variable declared on a Sequence or a Flowchart. Inside it, the host uses the nearest declaration of a name. For a variable per pass of a loop, put a Sequence in the body of the loop.
- **Reusable activities as a closed scope**: a body reads its own inputs, variables and step results.
- **Lost-update warning**: the host reports a lost update on the step when a write replaces a newer value.
- **Variable changes per step**: when the workflow records values, the inspection of a step lists the variables that it changed. The Variables tab of a run shows the current values. If a write replaces a newer value, the step gets a warning that names both writers.
- **Run history**: the steps that ran and their order.
- **Recorded step values and outcomes**: the outcome of each step in the inspection of a run. The inspection also shows its inputs and outputs if you turn on value recording in the **Properties** of the workflow. A Test Run records them without this setting. The host withholds secrets and sensitive values. An Ephemeral run never records inputs and outputs.

## Checks

- [ ] No input or output of a reusable activity is a context object that the body uses only in part.
- [ ] No object is both an input and an output of most reusable activities in a process.
- [ ] No variable contains a correlation id or a run id.
- [ ] No input gives a correlation id or a run id.
- [ ] No script only returns the correlation id or the id of the run.
- [ ] No script makes or splits a correlation id.
- [ ] Each variable has a type more specific than a generic object, or its description says why.
- [ ] At least one step reads each variable after the step that writes it.
- [ ] No two parallel paths write the same variable.
- [ ] No step exists only to change a status or progress value.
- [ ] No script copies an object, changes one field and writes it back.
- [ ] No script merges a returned object into a larger one.
