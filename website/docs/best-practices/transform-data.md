# Map data between shapes

## Problem

Data arrives in one shape and is needed in another. An application comes in as the intermediary's message; the policy administration wants its own format; the premium calculation wants a third.

Mapping is necessary work, but it is not a step of the business procedure. The quick way maps with scripts between the steps. A diagram of six business steps then shows thirty boxes, the same function is pasted in many scripts, and nobody can say what a value looks like at a given point without running the workflow.

Repair steps follow: "Fix structure", "Convert to list", a copy "to be safe". Each one hides a producer that returns the wrong shape.

## What you get without doing anything

- Inputs, outputs and variables have types. Publication checks the bindings between them.
- A reusable activity returns only its declared outputs.
- An expression on any input reads workflow data through fixed roots, such as the variables by name. Values are JSON.
- An expression on an input cannot change a variable. An expression that tries to change what it read [faults](../glossary.md#fault), so no copy is needed before a read.
- Built-in functions for new identifiers, Base64 for text and bytes, reading the bytes of a file, and a deep copy for the rare script that edits a copy of a value.
- JSON text, dates and numbers come from JavaScript itself.

Not done for you: a mapping of one whole message into another. That needs a mapping activity.

## Practice

**Give data a type where it enters, take fields where they are needed, and give a whole-message mapping to one named mapping activity.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive application] --> B[Map application to policy request]
    B --> C[Register policy]
    C --> D[Confirm to applicant]
```

| Situation | Use |
|---|---|
| A step needs one field, one sum or one filtered list of a larger value | An expression on the input that needs it |
| One message becomes another | The mapping activity, with the mapping selected by name |
| A calculation or a format is needed in more than one place | A function in a [script library](../glossary.md#script-library) or a [host function](../glossary.md#host-function), called by namespace and name |
| Logic belongs to this workflow and to no other | **Run JavaScript**, with values in through **Arguments** and one **Result** out |

## Why

- **Types make most mapping unnecessary.** A step that asks for a key, such as a policy number, gets a text, not "the whole request". Publication finds a wrong binding before a run does.
- **A projection on the input keeps the diagram short.** One field or one sum does not need a box of its own.
- **A named mapping has a version and an owner.** It changes without a change to the diagram, and a run shows which mapping it used.
- **A shared function exists once.** A pasted function drifts: a fix reaches one copy and not the others.
- **A repair step hides the real fault.** The producer keeps returning the wrong shape, and every new caller needs the same repair.

## Rules

1. **Data has a type.** Inputs, outputs and variables say what they hold. Use the free-form types only for data that has no fixed shape. See [Keep process context through the steps](carry-context.md).
2. **A small projection is an expression on the input that needs it.** One field, one sum, one filtered list. It does not get a box of its own.
3. **A whole-message mapping is one activity with a business name.** The mapping itself has a name and a version and lives outside the diagram.
4. **A shared function exists once.** It is a function in a script library or a host function. It is not pasted.
5. **Run JavaScript gets its values through its Arguments and returns them as its Result.** It does not read or write workflow variables.
6. **No repair steps.** A step that fixes structure, copies a value to protect it, or converts a type after the fact points at a producer with the wrong shape. Correct the producer.
7. **A library change is a release.** A script library is read when the host starts, not when the workflow is published. A change reaches every workflow that calls it at the next start of the host. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## In the workflow

1. Declare types on the inputs and outputs of each workflow and reusable activity, and on variables. Use the free-form types only for data that has no fixed shape.
2. Where a step needs one value from a larger one, write the expression on that input. Read the variable by name; do not first copy the field into a variable of its own.
3. Where a step needs a list derived from another list, write one expression that returns the list. Do not loop, append to a variable and read the variable afterwards.
4. Where one message becomes another, use the mapping activity. Select the mapping by name. Name the step after what it produces: "Map application to policy request".
5. Where a calculation or a format is needed in more than one place, call the shared function by its full name, namespace first. For example, `claims.formatAmount(variables.claim.amount)` calls the function `formatAmount` of the library that the operator loaded under the namespace `claims`. If the function does not exist, ask for it.
6. Use **Run JavaScript** only for logic that belongs to this workflow and to no other. Keep it short. Pass the values it needs in its **Arguments**, and bind its **Result** to a typed variable. Name the step after what it produces.
7. Do not copy a value before reading it. An expression on an input reads; it cannot change a variable.
8. Use the built-in functions for identifiers, Base64 and bytes, and the standard JavaScript objects for dates, numbers and JSON text.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A mapping activity: the source message and the mapping name in, a typed message out. Mappings are kept by name and version | Activity | A mapping of many lines is written inside an activity input, or a mapping script is fetched from a store and run in place |
| The mapping names as a pick list on the mapping activity | Pick list | A mapping name is typed into a step |
| Registered types for the messages that workflows exchange | Host setting | Most variables have a free-form type |
| A script library with the shared functions | Script library | The same function body appears in more than one script |
| Host functions for what a script cannot do itself, such as a look-up in reference data | Host function | A script needs data that only the host can reach |
| Activities that return the right shape | Activity | Steps named "Fix …", "Convert …" or "Temp …" follow a call or a mapping |

When you ask for a library function, give its name, its arguments and its result, with an example of each, and the scripts it replaces.

## Elsa 4 capabilities used

- **Typed inputs, outputs and variables**: on workflows and on reusable activities; bindings are checked at publication, and a declared output is the only thing a reusable activity returns.
- **Expressions**: JavaScript on any input. An expression reads workflow data through fixed roots, such as the variables by name, and cannot change a variable.
- **[Run JavaScript](../reference/activities/scripting/run-javascript.md)**: workflow-specific logic, with values in through Arguments and one Result out.
- **[Run JavaScript with workflow variables](../reference/activities/scripting/run-javascript.md)**: a Run JavaScript body reads and writes workflow variables by name. *Not yet run by the default host.*
- **Built-in functions**: new identifiers, Base64 for text and bytes, reading the bytes of a file, and a deep copy.
- **JavaScript libraries**: operator-supplied functions under a namespace, with completion in the editor.
- **Host functions**: functions under a namespace, JSON in and out.
- **Input options**: a pick list on an activity input, for the mapping name.

## Checks

- [ ] Every input and output of a workflow or reusable activity has a type.
- [ ] Every input, output or variable with a free-form type has a description that says why.
- [ ] No step exists only to copy a field into a variable.
- [ ] No script serializes and parses a value to copy it.
- [ ] No loop exists only to build a list.
- [ ] No function body occurs in more than one script.
- [ ] Every mapping between two messages is one mapping activity.
- [ ] Every mapping activity selects its mapping by name.
- [ ] No step repairs the result of the step before it.
- [ ] No step name starts with "Fix", "Convert" or "Temp".
- [ ] Every Run JavaScript step has a name that says what it produces.
- [ ] No Run JavaScript body reads or writes a workflow variable.
- [ ] The workflow has fewer Set Variable and Run JavaScript steps than business steps.
