---
id: carry-context
title: Keep process context through the steps
principles: [pass-data-narrowly, diagram-is-the-procedure]
capabilities: [correlation, workflow-instance-parameters, variables, variable-scopes, activity-definitions, run-history]
evidence: field
---

# Keep process context through the steps

## Problem

A process that runs through many steps needs to remember things: which request this is, which policy it is about, what was decided so far, what must be reported at the end.

The usual answer is one "context" object. It is built at the start, passed into every sub-process and returned by every sub-process, and each step adds something to it. After a while it holds the request, the identifiers, the decisions, the errors and the progress. Every sub-process depends on all of it, nobody knows which step reads which field, and two branches that each change a field overwrite each other.

## Practice

**Let the engine carry the identity of the run. Keep business state in typed variables. Give each sub-process only the values it needs and take back only what it produces.**

```mermaid
flowchart LR
    A["Receive change request<br/>keep: policy number, requested change"] --> B["Check change is allowed<br/>in: policy number, change<br/>out: reason"]
    B -->|Allowed| C["Calculate new premium<br/>in: policy number, change<br/>out: premium"]
    C --> D["Register change<br/>in: policy number, change, premium"]
```

Each step shows what goes in and what comes out. No step receives "the context".

Context has three kinds, and each has its own place:

| Kind | Examples | Where it lives |
|---|---|---|
| Identity of the run | The correlation id, the id of the run | In the engine. Every step can read it; none has to pass it on |
| Business state | Policy number, requested change, premium, decision | In typed variables of the workflow |
| Progress and history | Which steps ran, with what result, when | In the run history and the log; see [Leave a business audit trail](audit-trail.md) |

Four rules follow:

1. **Do not pass the identity of the run as data.** The engine holds the correlation id and gives it to the workflows the run dispatches.
2. **One variable per business fact, with a type.** "Premium" is a variable of a money type. It is not a field in an object called "data".
3. **A sub-process has inputs and outputs, not access to the caller's state.** What it needs is an input. What it produces is an output.
4. **Do not keep a status object by hand.** What ran and how it ended is in the run history. What the business must be able to read later is written by a step made for that.

## In the workflow

1. Set the correlation id once, at the start of the process. A run started with a correlation id has it from the first step. Otherwise use **Correlate** with the business key, before the first step that waits or dispatches.
2. Where a step needs the correlation id or the id of the run, for example in a message to another system, read it through a workflow instance parameter. Do not copy it into a variable and do not pass it into sub-processes. Inside a reusable activity the same parameter reads the same run.
3. Declare a variable for each business fact the process needs after the step that produces it. Give it the narrowest type that fits. Declare it on the workflow. A working value that only the steps inside a container use, such as a loop body, can be declared on that container.
4. Capture a step's output into a variable only when a later step reads it. A value used by the next step alone can be bound from the step's result.
5. For each reusable activity, bind each input to one value. Do not build an object to pass in, and do not pass a variable because "it might be needed".
6. Take back outputs one by one, into the variables they belong to. Do not merge a returned object into a larger one with a script.
7. In parallel branches, give each branch its own variable and combine the values after the branches. Two branches that change different fields of one object each write the whole object, and the engine reports the second write as a lost update.
8. Keep large documents out of variables; see [Handle large or sensitive values](payloads.md).

**In the body of a reusable activity:**

1. Read the activity's own inputs and its own variables. The variables of the calling workflow are not visible there, and two uses of the same activity never share values.
2. Declare the body's working values as variables of the activity.
3. Return results through the declared outputs.

## Provided by the .NET engineer

Nothing is required. What helps:

| What | Why |
|---|---|
| Named types for the business facts: policy number, money, period | So variables, inputs and outputs are typed, and a mismatch is found when the workflow is published |
| Activities that take business values as inputs and never a "context" | So a step's needs are visible in the diagram |
| Where a process is started through the API: a start request that carries the caller's reference as the correlation id | So the run has its identity from the first step |

Signs that something is missing:

- A script at the start of every workflow builds the correlation id.
- Variables are typed "object" because the right type is not offered.
- An activity has one input called "context", "data" or "request".

## Elsa 4 capabilities used

- **Correlation id**: set when the run starts or by **Correlate**; taken over by dispatched workflows unless they are given another; shown on the run, and a filter in the list of runs.
- **Workflow instance parameters**: an expression declares a parameter that reads the run's correlation id (empty when the run has none) or the id of the run.
- **Variables**: typed, declared on the workflow or on a container; inside a container the nearest declaration of a name is used.
- **Reusable activities as a closed scope**: a body reads its own inputs, variables and step results.
- **Write history**: every write to a variable is recorded with the step that made it, and a write that overwrites a newer value is reported as a lost update.
- **Run history**: the steps that ran, their results and their order.

Correlate inside a reusable activity sets the correlation id of the run that uses the activity. Waits that started earlier keep the correlation they had.

## Signs it is going wrong

- One object is an input and an output of nearly every sub-process.
- Scripts copy an object, change one field and write it back.
- The same one-line script that returns the correlation id appears on most steps.
- A sub-process breaks when a field is added to an object it does not use.
- A "status" or "progress" field is updated after every step.
- Most variables are typed as a generic object.

## Checks

- [ ] No input or output of a reusable activity is a context object that the body only partly uses.
- [ ] No correlation id or run id is stored in a variable or passed as an input.
- [ ] Every variable has a type more specific than a generic object, or a stated reason.
- [ ] Every variable is read by at least one step after the step that writes it.
- [ ] No two parallel branches write the same variable.
- [ ] No step exists only to update a status or progress value.
- [ ] No script merges a returned object into a larger one.
