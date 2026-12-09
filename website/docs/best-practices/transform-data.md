---
id: transform-data
title: Map data between shapes
principles: [diagram-is-the-procedure, activity-is-a-technical-capability, pass-data-narrowly]
capabilities: [typed-inputs-and-outputs, expressions, mapping-activity, javascript-libraries, host-functions]
evidence: field
---

# Map data between shapes

## Problem

Data arrives in one shape and is needed in another. An application comes in as the intermediary's message; the policy administration wants its own format; the premium calculation wants a third.

Mapping is necessary work, but it is not a step of the business procedure. When it is done with scripts between the steps, a diagram of six business steps shows thirty boxes, the same function is pasted in many scripts, and nobody can say what a value looks like at a given point without running the workflow.

## Practice

**Give data a type where it enters, take fields where they are needed, and give a whole-message mapping to one named mapping activity.**

```mermaid
flowchart LR
    A[Receive application] --> B[Map application to policy request]
    B --> C[Register policy]
    C --> D[Confirm to applicant]
```

Five rules follow:

1. **Data has a type.** Inputs, outputs and variables say what they hold. A step that needs a policy number asks for a text, not for "the whole request". Then most mapping is not needed. See [Keep process context](carry-context.md).
2. **A small projection is an expression on the input that needs it.** One field, one sum, one filtered list. It does not get a box of its own.
3. **A whole-message mapping is one activity with a business name.** The mapping itself has a name and a version and lives outside the diagram.
4. **A shared function exists once.** It is a function in a script library or a function the host registers. It is not pasted.
5. **No repair steps.** A step that fixes structure, copies a value to protect it, or converts a type after the fact points at a producer with the wrong shape. Correct the producer.

## In the workflow

1. Declare types on the inputs and outputs of each workflow and reusable activity, and on variables. Use the free-form types only for data that has no fixed shape.
2. Where a step needs one value from a larger one, write the expression on that input. Read the variable by name; do not first copy the field into a variable of its own.
3. Where a step needs a list derived from another list, write one expression that returns the list. Do not loop, append to a variable and read the variable afterwards.
4. Where one message becomes another, use the mapping activity. Select the mapping by name. Name the step after what it produces: "Map application to policy request".
5. Where a calculation or a format is needed in more than one place, call the shared function by its full name, namespace first. If it does not exist, ask for it.
6. Use **Run JavaScript** only for logic that belongs to this workflow and to no other. Keep it short. Bind its result to a typed variable.
7. Do not copy a value before reading it. An expression on an input reads; it cannot change a variable. An expression that tries to change what it read faults.
8. Use the built-in functions for identifiers, Base64 and bytes, and the standard JavaScript objects for dates, numbers and JSON text.

## Provided by the .NET engineer

| What | Why |
|---|---|
| A mapping activity: the source message and the mapping name in, a typed message out | So a whole-message mapping is one step, and the mapping language is one choice for the whole setup |
| A place where mappings are kept by name and version, and a pick list of the names on the activity | So a mapping changes without a change to the diagram, and a run shows which mapping it used |
| Registered types for the messages that workflows exchange | So inputs, outputs and variables can name them and publication checks the bindings |
| A script library with the shared functions | So a format or calculation exists once and is called by name |
| Host functions for what a script cannot do itself | For example a look-up in reference data |
| Activities that return the right shape | So no step is needed to repair a result |

A **script library** is a file or text with function declarations and nothing else. The host loads it under a namespace that the operator chooses, and every expression and Run JavaScript step can call its functions as namespace and function name. A library function works on the values it is given: it does not read or write workflow variables. The host reads a library when it starts, refuses to start when two functions have the same full name, and records with each run which version of the library it used.

A **host function** is written in .NET and registered with the host under a namespace. Its arguments and its result are JSON values. It has no effect outside the script. Work that changes another system is an activity, not a function.

Signs that something is missing:

- Steps named "Fix …", "Convert …" or "Temp …" follow a call or a mapping.
- The same function body appears in more than one script.
- Most variables have a free-form type.
- A script is fetched from a store and run in place.
- A mapping of a hundred lines is written inside an activity input.

## Elsa 4 capabilities used

- **Typed inputs, outputs and variables**: on workflows and on reusable activities; bindings are checked at publication, and a declared output is the only thing a reusable activity returns.
- **Expressions**: JavaScript on any input. An expression reads workflow data through fixed roots, such as the variables by name. Values are JSON; an expression on an input cannot change a variable.
- **Run JavaScript**: for workflow-specific logic with a bound result.
- **Built-in functions**: new identifiers, Base64 for text and bytes, reading the bytes of a file, and a deep copy for the rare script that edits a copy of a value. JSON text, dates and numbers come from JavaScript itself.
- **JavaScript libraries**: operator-supplied functions under a namespace, with completion in the editor.
- **Host functions**: .NET functions under a namespace, JSON in and out.
- **Custom activities**: for the mapping activity, with a pick list on the mapping name.

A library is host configuration and not part of a published workflow. A change to a library changes every workflow that calls it from the next start of the host, so treat a library change as a release.

## Signs it is going wrong

- A diagram has more Set Variable and Run JavaScript steps than business steps.
- A loop appends to a list variable and the next step reads the list.
- A value is serialized and parsed again "to be safe".
- A script is longer than the screen.
- A value changes type halfway: a number becomes a text, an object becomes a list of one.
- Nobody can say which fields a variable holds without opening a run.

## Checks

- [ ] Inputs and outputs of workflows and reusable activities are typed; free-form types are the exception and have a reason.
- [ ] No step exists only to copy a field into a variable.
- [ ] No script serializes and parses a value to copy it.
- [ ] No loop exists only to build a list.
- [ ] No function body occurs in more than one script.
- [ ] A mapping between two messages is one activity, and the mapping is referenced by name.
- [ ] No step repairs the result of the step before it.
- [ ] Every Run JavaScript step has a name that says what it produces.
