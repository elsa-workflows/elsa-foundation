---
id: configuration
title: Use configuration, constants and feature flags
principles: [configuration-is-named, routing-and-criteria-together, diagram-is-the-procedure]
capabilities: [host-functions, javascript-libraries, workflow-inputs, input-options, connections, standalone-triggers, decision-tables]
evidence: field
---

# Use configuration, constants and feature flags

## Problem

A workflow needs values that are not part of the request: the number of days a quote stays valid, the name of the schema for a product, whether automatic renewal is switched on, which system to call.

These values differ per environment or change over time, so they cannot be typed into the diagram. When each workflow reads a settings object and picks out what it needs in a script, the same parsing is pasted everywhere, a mistyped key is found only when the step runs, and a flag can change what a process does without any change to its diagram.

## Practice

**Every setting has a name and one place where it is read. A workflow asks for it by name or receives it as an input.**

```mermaid
flowchart LR
    A[Policy reaches renewal date] --> B{Is automatic renewal on for this product?}
    B -->|Yes| C[Renew policy]
    B -->|No| D[Create renewal task]
```

Five rules follow:

1. **A setting is asked for by name.** One registered function per group of settings returns the value. No script parses a settings object or searches a list for a key.
2. **A value with a fixed set of choices is a pick list.** The process engineer chooses "Funeral" from a list on the activity input and does not type a code.
3. **Other things are selected, not addressed.** A system is a named connection. A workflow is chosen from the list of workflows. A schema or a mapping is chosen by name. No address and no id is typed in.
4. **A feature flag is a named decision in the diagram.** The question is visible as a branch, and its criteria are where a domain expert can read them. See [Make a business decision](decide.md).
5. **A secret is not a setting.** Keys, passwords and tokens never come from a function that a script can call. See [Call another system](call-a-system.md) and [Handle large or sensitive values](payloads.md).

## In the workflow

1. For a value the process needs from its environment, look for the settings function and call it by its full name in the expression of the input that needs the value. Do not store it in a variable first, unless several steps must see the same value.
2. For a value that must stay the same for the whole run, declare a workflow input for it and let the starter pass it. An input is stored with the run, so the history shows which value the run used. A function is read each time a step calls it.
3. For a choice from a fixed set, select it from the pick list on the activity. If the input is a free text field and you type the same code in several workflows, ask for a pick list.
4. For another system, select the connection on the activity.
5. For another workflow, select it in **Dispatch Workflow**. A selected workflow is fixed when you publish. Where the workflow depends on data, see [Vary behaviour per product](vary-per-product.md).
6. For a feature flag, draw the question. Use **Evaluate Decision** with a decision table when the answer depends on data such as product or date, or a decision activity that the .NET engineer provides. Name the branch after the business question, not after the flag.
7. For a schedule, set the expression and the time zone on the trigger under **Operate → Triggers**, not in the workflow. A value that differs per trigger is a mapped input with a fixed value. See [Run a job over many items](process-many-items.md).
8. Use a variable with a default value only for a constant that belongs to this workflow alone. Give it a name that says what it means.

## Provided by the .NET engineer

| What | Why |
|---|---|
| A named settings function per group of settings, registered as a host function | So a workflow asks "quote validity in days" and gets a number. The function returns the one value asked for, as JSON, and never a secret |
| Small helper functions in a script library, where a setting needs a calculation around it | So the calculation exists once |
| Pick lists on activity inputs: a fixed list on the input, or an options provider for a list that comes from data | So product codes, schema names and mapping names are chosen and cannot be mistyped |
| Named connections for every system | So no address is a setting |
| A decision table or a decision activity for each feature flag that changes the process | So a flag is a visible question with named answers |
| A published list of the setting names and what each means | So process engineers find a setting without reading code |

A host function is registered with the host under a namespace, one registration per function. A script calls it as namespace and function name. The host refuses to start when a name is taken twice or a namespace collides with a built-in name. A library function is called the same way, under the namespace the operator chose for the library.

A pick list is declared on the activity input. A fixed list is written on the input itself, with a label per value when the label differs from the value. A list that depends on data comes from an options provider that the host registers under a key and that the input names. Both show as a dropdown or a check list in the designer.

Signs that something is missing:

- A script reads a whole settings object to use one field of it.
- The same lines that find an entry by key appear in many scripts.
- Workflow variables have defaults such as a schema key, a connector key or a product code.
- A version number is written as a literal inside a look-up script.
- A workflow has a variable whose default is the id of another workflow, a tenant or a party.

## Elsa 4 capabilities used

- **Host functions**: .NET functions under a namespace, callable from every expression and Run JavaScript step, JSON in and out.
- **JavaScript libraries**: operator-supplied functions under a namespace.
- **Workflow inputs**: typed, with defaults, stored with the run.
- **Input options**: fixed options, labelled options and options providers on activity inputs, shown as dropdown or check list.
- **Connections**: a system is selected by name.
- **Dispatch Workflow**: the workflow is selected from a list and fixed at publication.
- **Standalone triggers**: schedule settings and fixed input values live on the trigger.
- **Decisions**: a flag as a decision table with versions.

Functions and libraries are read when a step runs and are not part of a published workflow. A changed setting therefore reaches running workflows at their next step.

## Signs it is going wrong

- A setting key is misspelled in one workflow and the step falls back to a default without a word.
- Two workflows read the same setting under keys that differ in one letter.
- A flag is read in a script and the lines after an early return never run.
- The same code is spelled three ways across diagrams.
- A scheduled job runs on another job's schedule.
- Moving a workflow to another environment needs edits in the workflow.

## Checks

- [ ] No script parses a settings object or searches a list for a key.
- [ ] Every setting a workflow uses is read through a named function or declared as an input.
- [ ] No variable default holds an address, an id of another workflow, a tenant id or a party id.
- [ ] Values with a fixed set of choices are chosen from a pick list.
- [ ] Every feature flag that changes the process is a branch with a business question as its label.
- [ ] No setting that a script can read holds a secret.
- [ ] The workflow can move to another environment without a change to its definition.
