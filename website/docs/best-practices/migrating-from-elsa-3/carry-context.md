# Migrating from Elsa 3: process context

The Elsa 4 practice is on [Keep process context through the steps](../carry-context.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 did not give a dispatched workflow its caller's correlation id, and a script had to call a function to read it. Setups therefore built their own context:

1. A "transaction info" object, built at the start of the process and passed in and out of nearly every sub-workflow. Sub-workflows update it by script: identifiers, lock information, errors, decisions.
2. A correlation id composed by a script at every entry point, for example a new identifier joined to the caller's reference, and taken apart again by other scripts wherever one half is needed.
3. A Correlate step (the Elsa 3 activity) at the start of every sub-workflow, with the business key it was given.
4. Variables typed Object for almost everything, because the object travels as a whole.

A workflow used as an activity ran inside its caller, and a script in it could read a variable of the caller by name. Some sub-workflows relied on that without declaring anything.

In one analysed setup of 220 definitions:

- 52 definitions touched the transaction-info object, which was named 1,191 times in their text;
- 132 definitions correlated;
- the one-line script that returns the correlation id occurred 226 times, and the expression that splits the correlation id to get one half occurred 195 times;
- 1,169 of 1,686 variables were typed Object;
- the idiom that copies an object by serialising and parsing it occurred in 40 scripts, mostly where the context object is copied and merged back;
- of five script reads of a variable that the definition did not declare, two worked only because a caller happened to declare a variable of that name, and three had no declaration anywhere in the call chain.

## How to recognise it

Search your export for:

- An input and an output with the same name and type Object on many reusable definitions.
- Scripts that read an object, change a field and return it; scripts that serialise and parse an object to copy it.
- Scripts that only return the correlation id, the instance id or the business key.
- Scripts that build or split a correlation id.
- Elsa 3 Correlate steps at the start of reusable definitions.
- Variables typed Object, counted per definition.
- Script reads of a name that the definition does not declare as a variable or an input.
- Fields in the context object named status, progress, step or errors.

For the context object, list its fields and mark each: identity of the run, business state, or progress. Then list per sub-workflow which fields it reads and which it writes. That table is the migration plan for this page.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Correlation id passed to children as input or inside the context object | Carried by the engine to dispatched workflows |
| Script that returns the correlation id or the instance id | A workflow instance parameter |
| Composite correlation id, split by scripts | One correlation id; the other half is a typed variable or an input |
| Elsa 3 Correlate at the start of every sub-workflow | **Set Correlation Id** once, at the start of the process, or a correlation id given when the run starts |
| Context object in and out of every sub-workflow | Typed inputs for what the sub-process reads, typed outputs for what it produces |
| Script that merges a returned object into the context | Outputs captured into the variables they belong to |
| Read of a caller's variable from inside a sub-workflow | An input of the reusable activity |
| Status and error fields in the context | Run history, outcomes and faults |

## What the converter does

- The functions that read the correlation id and the instance id convert to a workflow instance parameter. The function that reads the instance name is refused (`VF-IMP-005`); pass the value as an input.
- Elsa 3 Correlate converts to **Set Correlation Id**, and Set Name converts. In a reusable body they act on the calling workflow's run, as in Elsa 3.
- A script call that sets the correlation id converts in a Run JavaScript body the converter supports, and is refused elsewhere and in a reusable body (`VF-IMP-005`); use **Set Correlation Id** there.
- A variable or input whose generated accessor has a built-in name, such as CorrelationId, is refused (`VF-IMP-002`); rename it.
- A converted reusable body reads its own inputs and variables. A caller's inputs and variables are not visible in it; pass what the body needs as an input before you export.
- A script in a reusable body that sets one of the body's inputs is refused (`VF-IMP-005`); copy the input into a variable and set that.
- Every variable converts with its declared type, Object included, and is stored with the run. The context object converts as it is. Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the fields of each context object and mark them: identity, business state, progress | Workflow engineer |
| Per sub-workflow, list which fields it reads and writes | Workflow engineer |
| Find reads of undeclared names in reusable bodies and turn them into inputs, before export | Workflow engineer |
| Decide the correlation id: one value, set once; move the other half to a variable | Workflow engineer and platform team |
| Provide named types for the business facts | Platform team |
| Replace the context input and output by typed inputs and outputs, sub-workflow by sub-workflow | Workflow engineer |
| Remove status, progress and error fields; rely on run history, outcomes and faults | Workflow engineer |

A sound order is: fix the undeclared reads before the export, convert, then narrow the sub-processes from the innermost outward, each together with its call sites.
