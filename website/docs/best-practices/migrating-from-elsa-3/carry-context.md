# Migrating from Elsa 3: process context

The Elsa 4 practice is on [Keep process context through the steps](../carry-context.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

Elsa 3 did not give a dispatched workflow the correlation id of its caller. To read the correlation id, a script had to call a function. So setups built their own context:

1. A "transaction info" object. A workflow builds it at the start and passes it in and out of nearly every sub-workflow. Sub-workflows change it by script: identifiers, lock information, failures, decisions.
2. A correlation id that a script composes at every entry point. For example, the script joins a new identifier to the reference of the caller. Other scripts split it again where they need one half.
3. A Correlate step (the Elsa 3 activity) at the start of every sub-workflow, with the business key that the step got.
4. Variables typed Object for almost everything, because the object goes from step to step as a whole.

A workflow used as an activity ran inside its caller. A script in it could read a variable of the caller by name. Some sub-workflows used this and declared nothing.

In one analysed setup of 220 definitions:

- 52 definitions used the transaction-info object. Their text named it 1,191 times;
- 132 definitions correlated;
- the one-line script that returns the correlation id appeared 226 times. The expression that splits the correlation id to get one half appeared 195 times;
- 1,169 of 1,686 variables were typed Object;
- 40 scripts copied an object: they serialised it and parsed it again. Most of these scripts copied the context object and merged it back;
- there were five script reads of a variable that the definition did not declare. Two of them worked only because a caller declared a variable with that name by chance. Three had no declaration anywhere in the call chain.

## How to recognise it

Search your export for:

- An input and an output with the same name and type Object on many reusable definitions.
- Scripts that read an object, change a field and return it. Scripts that serialise and parse an object to copy it.
- Scripts that only return the correlation id, the instance id or the business key.
- Scripts that build or split a correlation id.
- Elsa 3 Correlate steps at the start of reusable definitions.
- Variables typed Object, counted for each definition.
- Script reads of a name that the definition does not declare as a variable or an input.
- Fields in the context object named status, progress, step or errors.

For the context object, list its fields. Mark each field as one of: identity of the run, business state, or progress. Then, for each sub-workflow, list which fields it reads and which fields it writes. That table is the migration plan for this page.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Correlation id passed to children as input or inside the context object | The host gives it to dispatched workflows |
| Script that returns the correlation id or the instance id | A workflow instance parameter |
| Composite correlation id, split by scripts | One correlation id. The other half is a typed variable or an input |
| Elsa 3 Correlate at the start of every sub-workflow | **Set Correlation Id** once, at the start of the workflow, or a correlation id given when the run starts |
| Context object in and out of every sub-workflow | Typed inputs for what the sub-process reads. Typed outputs for what it produces |
| Script that merges a returned object into the context | Outputs captured into the variables that they belong to |
| Read of a caller's variable from inside a sub-workflow | An input of the reusable activity |
| Status and error fields in the context | Run history, outcomes and faults |

## What the converter does

- The converter changes the functions that read the correlation id and the instance id into a workflow instance parameter. It refuses the function that reads the instance name (`VF-IMP-005`). Give the value as an input.
- The converter changes the Elsa 3 Correlate into **Set Correlation Id**. It also converts Set Name. In a reusable body, they act on the run of the calling workflow, as in Elsa 3.
- The converter changes a script call that sets the correlation id in a Run JavaScript body that it supports. It refuses this call in other places and in a reusable body (`VF-IMP-005`). Use **Set Correlation Id** there.
- The converter refuses a variable or input whose generated accessor has a built-in name, such as CorrelationId (`VF-IMP-002`). Rename it.
- A converted reusable body reads its own inputs and variables. It cannot see the inputs and variables of a caller. Before you export, give the body what it needs as an input.
- The converter refuses a script in a reusable body that sets one of the inputs of the body (`VF-IMP-005`). Copy the input into a variable and set the variable.
- The converter keeps the declared type of every variable, also Object. The host stores a variable with the run, unless its storage driver keeps it in memory or in another place. The context object stays as it is. The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the fields of each context object and mark them: identity, business state, progress | Workflow engineer |
| For each sub-workflow, list which fields it reads and writes | Workflow engineer |
| Before the export, find reads of undeclared names in reusable bodies and change them into inputs | Workflow engineer |
| Decide the correlation id: one value, set once. Move the other half to a variable | Workflow engineer and platform team |
| Supply named types for the business facts | Platform team |
| Replace the context input and output with typed inputs and outputs, one sub-workflow at a time | Workflow engineer |
| Remove status, progress and error fields. Use run history, outcomes and faults | Workflow engineer |

A sound order is:

1. Correct the undeclared reads before the export.
2. Convert.
3. Make the sub-processes narrower, from the innermost to the outermost. Change each one together with its call sites.
