# Use configuration, constants and feature flags

## Problem

A workflow needs values that are not part of the request: the number of days a quote stays valid, the name of the schema for a product, whether automatic renewal is switched on, which system to call.

These values differ per environment or change over time, so they cannot be typed into the diagram. The quick way gives each workflow a settings object that a script parses to pick out what it needs. The same parsing is then pasted everywhere, a mistyped key is found only when the step runs, and a flag can change what a process does without any change to its diagram.

## What you get without doing anything

- A [host function](../glossary.md#host-function) is called by namespace and name from every expression and Run JavaScript step. It is read when the step runs.
- A workflow input is typed, can have a default, and is stored with the run.
- An activity input can offer a pick list: fixed values, values with labels, or a list that comes from data.
- A system is selected by its [connection](../glossary.md#connection) name.
- A workflow picked from the list in **Dispatch Workflow** is checked and fixed when the caller is published.
- A [standalone trigger](../glossary.md#standalone-trigger) holds its schedule, its time zone and fixed input values outside the workflow.
- A decision table holds a flag as a decision with versions.

Not done for you: a setting read through a function is not fixed for the run. A changed setting reaches running workflows at their next step that reads it.

## Practice

**Every setting has a name and one place where it is read. A workflow asks for it by name or receives it as an input.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Policy reaches renewal date] --> B{Is automatic renewal on for this product?}
    B -->|Yes| C[Renew policy]
    B -->|No| D[Create renewal task]
```

| The value | Use |
|---|---|
| Differs per environment or changes over time | A named setting, read through a function in the expression that needs it |
| Must stay the same for the whole run | A workflow input, passed by the starter |
| One of a fixed set of choices | A pick list on the activity input |
| Another system | A connection, selected on the activity |
| Another workflow | **Dispatch Workflow**, with the workflow picked from the list |
| A switch that changes the process | A decision with a business question, drawn as a branch |
| A schedule | A standalone trigger |
| A constant that belongs to this workflow alone | A variable with a default value and a name that says what it means |

## Why

- **One name, one place.** A setting read through one function is spelled once. A key parsed in fifty scripts is misspelled in one of them, and the step falls back to a default without a word.
- **A choice from a list cannot be mistyped.** A code typed into three workflows is spelled three ways.
- **A flag that changes the process is a decision.** Read in a script, it changes the route without a change to the diagram. Drawn as a question, it shows what it switches.
- **A workflow moves between environments unchanged.** Addresses, ids and values that differ per environment are not in the definition.
- **A setting is a contract.** Every workflow that reads it depends on its name and meaning. A change is a release for all of them. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Rules

1. **A setting is asked for by name.** One function per group of settings returns the value asked for. No script parses a settings object or searches a list for a key.
2. **A value with a fixed set of choices is a pick list.** The workflow engineer chooses "Funeral" from a list on the activity input and does not type a code.
3. **Other things are selected, not addressed.** A system is a named connection. A workflow is chosen from the list of workflows. A schema or a mapping is chosen by name. No address and no id is typed into a workflow. An id that a business table holds, such as a workflow id in a product table, is data owned by the business, chosen from a list when the row is made. See [Vary behaviour per product or party](vary-per-product.md).
4. **A feature flag is a named decision in the diagram.** The question is visible as a branch, and its criteria are where a domain expert can read them. See [Make a business decision](decide.md).
5. **A secret is not a setting.** Keys, passwords and tokens never come from a function that a script can call. See [Call another system](call-a-system.md) and [Handle large or sensitive values](payloads.md).
6. **Never change the meaning of a setting under the same name.** A setting that must mean something else gets a new name. The old name stays until no workflow reads it.

## In the workflow

1. For a value the process needs from its environment, call the settings function by its full name, namespace first, in the expression of the input that needs the value. For example, `quotes.validityDays()` calls the function `validityDays` that the platform team provides under the namespace `quotes`. Do not store the value in a variable first, unless several steps must see the same value.
2. For a value that must stay the same for the whole run, declare a workflow input for it and let the starter pass it. An input is stored with the run, so the history shows which value the run used. A function is read each time a step calls it.
3. For a choice from a fixed set, select it from the pick list on the activity. If the input is a free text field and you type the same code in several workflows, ask for a pick list.
4. For another system, select the connection on the activity.
5. For another workflow, select it in **Dispatch Workflow**. A selected workflow is fixed when you publish. Where the workflow depends on data, see [Vary behaviour per product or party](vary-per-product.md).
6. For a feature flag, draw the question. Use **Evaluate Decision** with a decision table when the answer depends on data such as product or date, or a decision activity that the platform team provides. Name the branch after the business question, not after the flag.
7. For a schedule, set the expression and the time zone on the trigger under **Operate → Triggers**, not in the workflow. A value that differs per trigger is a mapped input with a fixed value. See [Run a job over many items](process-many-items.md).
8. Use a variable with a default value only for a constant that belongs to this workflow alone. Give it a name that says what it means.
9. In the workflow's description, list the settings it reads, so that their owners can find it.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A named settings function per group of settings. It returns the one value asked for, as JSON, and never a secret | Host function | A script reads a whole settings object to use one field of it, or the same lines that find an entry by key appear in many scripts |
| Named settings, such as the quote validity in days | Setting | A constant that the business may change is typed into a step or held in a variable default |
| Small helper functions, where a setting needs a calculation around it | Script library | The same calculation around a setting appears in several scripts |
| Pick lists on activity inputs, fixed or from data, for product codes, schema names, mapping names, tenants and parties | Pick list | A variable default holds a schema key, a product code, a tenant id or a party id, or the same code is typed in several workflows |
| A named connection for every system | Connection | A variable default holds an address or a connector key |
| A decision table or a decision activity for each feature flag that changes the process | Decision activity | A flag is read in a script or in a condition |
| A published list of the setting names and what each means | Report | A workflow engineer cannot find a setting without reading code |

When you ask for a settings function, give the name of each setting, its type, what it means, and its value per environment.

## Elsa 4 capabilities used

- **Host functions**: functions under a namespace, callable from every expression and Run JavaScript step, JSON in and out, read when the step runs.
- **JavaScript libraries**: operator-supplied functions under a namespace.
- **Workflow inputs**: typed, with defaults, stored with the run.
- **Input options**: fixed options, labelled options and options from data on activity inputs, shown as dropdown or check list.
- **Connections**: a system is selected by name.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: the workflow is selected from a list and fixed at publication.
- **Standalone triggers**: schedule settings and fixed input values live on the trigger.
- **Decisions**: a flag as a decision table with versions.

## Checks

- [ ] No script parses a settings object.
- [ ] No script searches a list for a key.
- [ ] Every setting a workflow uses is read through a named function or declared as an input.
- [ ] No variable default holds an address.
- [ ] No variable default holds an id of another workflow, a tenant id or a party id.
- [ ] Every input with a fixed set of choices is chosen from a pick list.
- [ ] Every feature flag that changes the process is a branch with a business question as its label.
- [ ] No setting that a script can read holds a secret.
- [ ] Every schedule is set on a trigger, not read by a script.
- [ ] The workflow's description lists the settings it reads.
- [ ] The workflow can move to another environment without a change to its definition.
