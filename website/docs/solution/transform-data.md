# Map data between shapes

## Problem

Data arrives in one shape, and a step needs it in another shape. For example, an application arrives as the message of the intermediary. The policy administration wants its own format. The premium calculation wants a third format.

Mapping is necessary work, but it is not a step of the business procedure. The quick way maps with scripts between the steps. Then a diagram of six business steps shows thirty steps. Many scripts contain a copy of the same function. Without a run of the workflow, nobody can say what a value looks like at a given point.

Repair steps follow: "Fix structure", "Convert to list", a copy "to be safe". Each one hides a producer that returns the wrong shape.

## What Elsa 4 does for you

- Inputs, outputs and variables have types. Publication checks the bindings between them.
- A reusable activity returns only its declared outputs.
- An expression on any input reads workflow data through fixed roots, such as the variables by name. Values are JSON.
- An expression on an input cannot change a variable. An expression that tries to change what it read [faults](../glossary.md#fault), so a read needs no copy first.
- Built-in functions give new identifiers, Base64 for text and bytes, and the bytes of a file. They also give a deep copy for the rare script that edits a copy of a value.
- JSON text, dates and numbers come from JavaScript itself.

Elsa does not do this for you: a mapping of one whole message into another. That needs a mapping activity.

## Practice

**Give data a type where it enters. Take fields where the steps need them. Give a whole-message mapping to one named mapping activity.**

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
| More than one place needs a calculation or a format | A function in a [script library](../glossary.md#script-library) or a [host function](../glossary.md#host-function), called by namespace and name |
| Logic belongs to this workflow and to no other | **Run JavaScript**, with values in through **Arguments** and one **Value** out |

## Why

- **Types make most mapping unnecessary.** A step that asks for a key, such as a policy number, gets a text, not "the whole request". Publication finds a wrong binding before a run does.
- **A projection on the input keeps the diagram short.** One field or one sum does not need a step of its own.
- **A named mapping has a version and an owner.** It changes without a change to the diagram, and a run shows which mapping it used.
- **A shared function exists once.** Copies of a function become different: a fix reaches one copy and not the others.
- **A repair step hides the real fault.** The producer continues to return the wrong shape, and every new caller needs the same repair.

## Rules

1. **Data has a type.** Inputs, outputs and variables say what they hold. Use the free-form types only for data that has no fixed shape. See [Carry the right data](../best-practices/carry-the-right-data.md).
2. **A small projection is an expression on the input that needs it.** One field, one sum, one filtered list. It does not get a step of its own.
3. **A whole-message mapping is one activity with a business name.** The mapping itself has a name and a version. It is outside the diagram.
4. **A shared function exists once.** It is a function in a script library or a host function. It has no copies.
5. **Run JavaScript gets its values through its Arguments and returns them as its Result.** It does not read or write workflow variables.
6. **No repair steps.** A step can fix structure, copy a value to protect it, or change a type after the fact. Such a step shows a producer with the wrong shape. Correct the producer.
7. **A library change is a release.** The host reads a script library when the shell starts, not when the workflow engineer publishes the workflow. A change reaches every workflow that calls the library when the shell starts again, for example at a restart of the host. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## In the workflow

1. Declare types on the inputs and outputs of each workflow and reusable activity. Also declare types on variables. Use the free-form types only for data that has no fixed shape.
2. If a step needs one value from a larger value, write the expression on that input. Read the variable by name. Do not first copy the field into a variable of its own.
3. If a step needs a list that comes from another list, write one expression that returns the list. Do not build the list in a loop that adds to a variable.
4. If one message becomes another, use the mapping activity. Select the mapping by name. Name the step after what it produces: "Map application to policy request".
5. If more than one place needs a calculation or a format, call the shared function. Use its full name, with the namespace first. For example, `claims.formatAmount(variables.claim.amount)` calls the function `formatAmount` of the library that the operator loaded under the namespace `claims`. If the function does not exist, ask for it.
6. Use **Run JavaScript** only for logic that belongs to this workflow and to no other. Keep it short. Pass the values that it needs in its **Arguments**. Bind its **Value** to a typed variable. Name the step after what it produces.
7. Do not copy a value before you read it. An expression on an input reads the value. It cannot change a variable.
8. Use the built-in functions for identifiers, Base64 and bytes. Use the standard JavaScript objects for dates, numbers and JSON text.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A mapping activity: the source message and the mapping name in, a typed message out. Each mapping has a name and a version | Activity | An activity input contains a mapping of many lines. Or a step gets a mapping script from a store and runs it in place |
| The mapping names as a pick list on the mapping activity | Pick list | A person types a mapping name into a step |
| Registered types for the messages that workflows exchange | Host setting | Most variables have a free-form type |
| A script library with the shared functions | Script library | The same function body is in more than one script |
| Host functions for what a script cannot do itself, such as a look-up in reference data | Host function | A script needs data that only the host can reach |
| Activities that return the right shape | Activity | Steps named "Fix …", "Convert …" or "Temp …" follow a call or a mapping |

When you ask for a library function, give its name, its arguments and its result, with an example of each. Also give the scripts that it replaces.

## Elsa 4 capabilities used

- **Typed inputs, outputs and variables**: workflows and reusable activities have them. The host checks the bindings when you publish. A reusable activity returns only its declared outputs.
- **Expressions**: JavaScript on any input. An expression reads workflow data through fixed roots, such as the variables by name. It cannot change a variable.
- **[Run JavaScript](../reference/activities/scripting/run-javascript.md)**: logic that belongs to one workflow. Values go in through Arguments. One Result comes out.
- **[Run JavaScript with workflow variables](../reference/activities/scripting/run-javascript.md)**: a Run JavaScript body reads and writes workflow variables by name.
- **Built-in functions**: functions that make new identifiers and a deep copy. Others convert text and bytes to and from Base64. Another reads the bytes of a file.
- **JavaScript libraries**: functions that the operator supplies under a namespace. The editor completes their names.
- **Host functions**: functions under a namespace. They take JSON and return JSON.
- **Input options**: a pick list on an activity input, for the mapping name.

## Checks

- [ ] Every input and output of a workflow or reusable activity has a type.
- [ ] Every input, output or variable with a free-form type has a description that says why.
- [ ] No step exists only to copy a field into a variable.
- [ ] No script serializes and parses a value to copy it.
- [ ] No loop exists only to build a list.
- [ ] No function body appears in more than one script.
- [ ] Every mapping between two messages is one mapping activity.
- [ ] Every mapping activity selects its mapping by name.
- [ ] No step repairs the result of the step before it.
- [ ] No step name starts with "Fix", "Convert" or "Temp".
- [ ] Every Run JavaScript step has a name that says what it produces.
- [ ] No Run JavaScript body reads or writes a workflow variable.
- [ ] The workflow has fewer Set Variable and Run JavaScript steps than business steps.
