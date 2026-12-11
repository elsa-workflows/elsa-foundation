# Keep process context through the steps

## Problem

A process that runs through many steps needs to remember things: which request this is, which policy it is about, what was decided so far, what must be reported at the end.

The usual answer is one "context" object. It is built at the start, passed into every sub-process and returned by every sub-process, and each step adds something to it. After a while it holds the request, the identifiers, the decisions, the errors and the progress. Every sub-process depends on all of it, and nobody knows which step reads which field. Two branches that each change a field overwrite each other.

## What you get without doing anything

- Every run has an id. A run started with a [correlation id](../glossary.md#correlation-id) has it from the first step.
- A workflow started by **Dispatch Workflow** takes over the correlation id of the run that started it, unless it is given another.
- Every step can read the correlation id and the id of the run through a workflow instance parameter. Inside a [reusable activity](../glossary.md#reusable-activity) the same parameter reads the run that uses the activity.
- The run history keeps which steps ran, in which order, with which results.
- Every write to a variable is recorded with the step that made it. A write that overwrites a newer value is reported as a lost update.
- The body of a reusable activity is a closed scope: it cannot read the variables of its caller.

Business state is not kept for you. Each fact the process needs later must be a variable that a step writes.

## Practice

**Let the engine carry the identity of the run. Keep business state in typed variables. Give each sub-process only the values it needs and take back only what it produces.**

For example, in an insurance company:

```mermaid
flowchart LR
    A["Receive change request<br/>keep: policy number, requested change"] --> B["Check change is allowed<br/>in: policy number, change<br/>out: reason"]
    B -->|Allowed| C["Calculate new premium<br/>in: policy number, change<br/>out: premium"]
    C --> D["Register change<br/>in: policy number, change, premium"]
```

| Kind of context | Examples | Where it lives |
|---|---|---|
| Identity of the run | The correlation id, the id of the run | In the engine. Every step can read it; none has to pass it on |
| Business state | Policy number, requested change, premium, decision | In typed variables of the workflow |
| Progress and history | Which steps ran, with what result, when | In the run history; evidence in the system of record, see [Leave a business audit trail](audit-trail.md) |

## Why

- **A context object couples every step to every field.** A sub-process that receives it depends on all of it, and breaks when a field it never used changes.
- **Nobody can tell who reads what.** With one object, the diagram does not show which step needs which value. With inputs and outputs, it does.
- **Parallel branches overwrite each other.** Two branches that change different fields of one object each write the whole object.
- **The engine already knows the identity and the history of the run.** Keeping them by hand duplicates them and lets the copy drift.

## Rules

1. **Do not pass the identity of the run as data.** The engine holds the correlation id and gives it to the workflows the run dispatches.
2. **One variable per business fact, with a type.** For example, "Premium" is a variable of a money type. It is not a field in an object called "data".
3. **A sub-process has inputs and outputs, not access to the caller's state.** What it needs is an input. What it produces is an output. See [Build a process from sub-processes](compose.md).
4. **Do not keep a status object by hand.** What ran and how it ended is in the run history. What the business must be able to read later is written by a step made for that.
5. **Keep large and sensitive values out of variables.** See [Handle large or sensitive values](payloads.md).

## In the workflow

1. Set the correlation id once, at the start of the process. A run started with a correlation id has it from the first step. Otherwise use **Set Correlation Id** with the business key, before the first step that waits or dispatches.
2. Where a step needs the correlation id or the id of the run, for example in a message to another system, read it through a workflow instance parameter. Do not copy it into a variable and do not pass it into sub-processes.
3. Declare a variable for each business fact the process needs after the step that produces it. Give it the narrowest type that fits. Declare it on the workflow. A working value that only the steps inside a container use, such as a loop body, can be declared on that container.
4. Capture a step's output into a variable only when a later step reads it. A value used by the next step alone can be bound from the step's result.
5. For each reusable activity, bind each input to one value. Do not build an object to pass in, and do not pass a variable because "it might be needed".
6. Take back outputs one by one, into the variables they belong to. Do not merge a returned object into a larger one with a script.
7. In parallel branches, give each branch its own variable and combine the values after the branches.
8. Keep large documents out of variables; see [Handle large or sensitive values](payloads.md).

**In the body of a reusable activity:**

1. Read the activity's own inputs and its own variables. Two uses of the same activity never share values.
2. Declare the body's working values as variables of the activity.
3. Return results through the declared outputs.
4. **Set Correlation Id** inside a reusable activity sets the correlation id of the run that uses the activity. Waits that started earlier keep the correlation id they had.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Named types for the business facts, such as a policy number, money and a period | Activity | Variables are typed "object" because the right type is not offered |
| Activities that take business values as inputs and never a "context" | Activity | An activity has one input called "context", "data" or "request" |
| A start request through the API that carries the caller's reference as the correlation id | Agreement | A script at the start of every workflow builds the correlation id |

## Elsa 4 capabilities used

- **Correlation id**: set when the run starts or by **Set Correlation Id**; taken over by dispatched workflows unless they are given another; shown on the run, and a filter in the list of runs.
- **Workflow instance parameters**: an expression declares a parameter that reads the run's correlation id (empty when the run has none) or the id of the run.
- **Variables**: typed, declared on the workflow or on a container; inside a container the nearest declaration of a name is used.
- **Reusable activities as a closed scope**: a body reads its own inputs, variables and step results.
- **Write history**: every write to a variable is recorded with the step that made it, and a write that overwrites a newer value is reported as a lost update.
- **Run history**: the steps that ran, their results and their order.

## Checks

- [ ] No input or output of a reusable activity is a context object that the body only partly uses.
- [ ] No object is both an input and an output of most reusable activities in a process.
- [ ] No correlation id or run id is stored in a variable.
- [ ] No correlation id or run id is passed as an input.
- [ ] No script only returns the correlation id or the id of the run.
- [ ] No script builds or splits a correlation id.
- [ ] Every variable has a type more specific than a generic object, or its description says why.
- [ ] Every variable is read by at least one step after the step that writes it.
- [ ] No two parallel branches write the same variable.
- [ ] No step exists only to update a status or progress value.
- [ ] No script copies an object, changes one field and writes it back.
- [ ] No script merges a returned object into a larger one.
