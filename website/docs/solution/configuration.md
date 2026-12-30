# Use configuration, constants and feature flags

## Problem

A workflow needs values that are not part of the request. For example:

- the number of days that a quote is valid
- the name of the schema for a product
- if automatic renewal is on
- which system to call

These values are different in each environment or change over time. So you cannot type them into the diagram. The quick way gives each workflow a settings object, and a script parses it to get the values that it needs. Then:

- Each workflow contains a copy of the same parse code.
- You see a wrong key only when the step runs.
- A flag can change what a process does, but the diagram does not change.

## What Elsa 4 does for you

- Each JavaScript expression and each Run JavaScript step can call a [host function](../glossary.md#host-function) by namespace and name. The host reads the function when the step runs.
- A workflow input has a type and can have a default. The host fills the default on a start through the runtime API, a standalone trigger, a Test Run or **Dispatch Workflow**. The host stores the inputs with the run.
- An activity input can offer a pick list. The list contains fixed values, values with labels, or values from data.
- You select a system by the name of its [connection](../glossary.md#connection).
- In **Dispatch Workflow**, you pick a workflow from the list. The host checks its inputs when you publish the caller.
- A [standalone trigger](../glossary.md#standalone-trigger) keeps its schedule, its time zone and fixed input values outside the workflow.
- A decision table keeps a flag as a decision with versions.

Elsa does not do this for you: a setting that a function reads is not fixed for the run. If a setting changes, a running workflow gets the new value at its next step that reads it.

## Practice

**Each setting has a name and one place where the host reads it. A workflow asks for it by name or gets it as an input.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Policy reaches renewal date] --> B{Is automatic renewal on for this product?}
    B -->|Yes| C[Renew policy]
    B -->|No| D[Create renewal task]
```

| The value | Use |
|---|---|
| Is different in each environment or changes over time | A named setting. The expression that needs it reads it through a function |
| Must stay the same for the full run | A workflow input. The starter gives it |
| Is one of a fixed set of choices | A pick list on the activity input |
| Is another system | A connection, selected on the activity |
| Is another workflow | **Dispatch Workflow**, with the workflow picked from the list |
| Is a switch that changes the process | A decision with a business question, drawn as a path |
| Is a schedule | A standalone trigger |
| Is a constant that belongs to this workflow only | A variable with a default value and a name that says what it means |

## Why

- **One name, one place.** One function reads the setting, so the name has one spelling. If fifty scripts parse a key, one of them has a wrong spelling. That step then uses a default and tells nobody.
- **You cannot mistype a choice from a list.** If you type a code into three workflows, it gets three spellings.
- **A flag that changes the process is a decision.** If a script reads the flag, the path changes but the diagram does not. If you draw the flag as a question, the diagram shows what it changes.
- **A workflow moves between environments without a change.** The definition does not contain the addresses, ids and values that are different in each environment.
- **A setting is a contract.** Each workflow that reads it depends on its name and meaning. A change is a release for all of them. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Rules

1. **Ask for a setting by name.** One function for each group of settings returns the value that you ask for. No script parses a settings object or searches a list for a key.
2. **A value with a fixed set of choices is a pick list.** The workflow engineer chooses "Funeral" from a list on the activity input. The workflow engineer does not type a code.
3. **Select other things. Do not type their address.**
   - A system is a named connection.
   - You choose a workflow from the list of workflows.
   - You choose a schema or a mapping by name.
   - Nobody types an address or an id into a workflow.

   A business table can contain an id, such as a workflow id in a product table. That id is data that the business owns. Somebody chooses it from a list when they make the row. See [Split a large process](../best-practices/split-a-process.md).
4. **A feature flag is a named decision in the diagram.** The question is visible as a path. Its criteria are where a domain expert can read them. See [Keep decision rules out of the flow](../best-practices/keep-rules-out-of-the-flow.md).
5. **A secret is not a setting.** Keys, passwords and tokens never come from a function that a script can call. See [Call another system](call-a-system.md) and [Keep large and sensitive values safe](payloads.md).
6. **Never change the meaning of a setting and keep the same name.** If a setting must have a different meaning, give it a new name. Keep the old name until no workflow reads it.

## In the workflow

1. A process may need a value from its environment. For that value, call the settings function by its full name, namespace first. Do this in the expression of the input that needs the value. For example, `quotes.validityDays()` calls the function `validityDays` from the platform team, in the namespace `quotes`. Do not keep the value in a variable first. Use a variable only if more than one step must see the same value.
2. A value may need to stay the same for the full run. For that value, declare a workflow input. The starter gives the value. The host stores an input with the run, so the history shows which value the run used. The host reads a function each time a step calls it.
3. For a choice from a fixed set, select it from the pick list on the activity. The input can be a free text field, with the same code in more than one workflow. Then ask for a pick list.
4. For another system, select the connection on the activity.
5. For another workflow, select it in **Dispatch Workflow**. A selected workflow is fixed when you publish. If the workflow depends on data, see [Split a large process](../best-practices/split-a-process.md).
6. For a feature flag, draw the question.
   - If the answer depends on data such as product or date, use **Evaluate Decision** with a decision table.
   - Otherwise, use a decision activity from the platform team.
   - Name the path after the business question, not after the flag.
7. For a schedule, set the expression and the time zone on the trigger under **Operate → Triggers**, not in the workflow. If a value is different for each trigger, make it a mapped input with a fixed value. See [Process many items](../best-practices/process-many-items.md).
8. Use a variable with a default value only for a constant that belongs to this workflow only. Give it a name that says what it means.
9. In the description of the workflow, list the settings that it reads. Then their owners can find the workflow.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A named settings function for each group of settings. It returns the one value that you ask for, as JSON, and never a secret | Host function | A script reads a full settings object to use one field of it. Or many scripts contain the same lines that find an entry by key |
| Named settings, such as the number of days that a quote is valid | Setting | Somebody types a constant that the business can change into a step or into the default of a variable |
| Small helper functions, where a setting needs a calculation around it | Script library | More than one script contains the same calculation around a setting |
| Pick lists on activity inputs, fixed or from data, for product codes, schema names, mapping names, tenants and parties | Pick list | The default of a variable contains a schema key, a product code, a tenant id or a party id. Or you type the same code in more than one workflow |
| A named connection for each system | Connection | The default of a variable contains an address or a connector key |
| A decision table or a decision activity for each feature flag that changes the process | Decision activity | A script or a condition reads a flag |
| A published list of the setting names and the meaning of each | Report | A workflow engineer cannot find a setting without reading code |

When you ask for a settings function, give the name of each setting, its type and its meaning. Also give its value in each environment.

## Elsa 4 capabilities used

- **Host functions**: functions in a namespace that each JavaScript expression and Run JavaScript step can call. They take JSON and return JSON. The host reads them when the step runs.
- **JavaScript libraries**: functions in a namespace that the operator supplies.
- **Workflow inputs**: each input has a type and can have a default. The host stores the inputs with the run.
- **Input options**: fixed options, options with labels and options from data on activity inputs. Studio shows them as a dropdown or a check list.
- **Connections**: you select a system by name.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: you select the workflow from a list. The host checks its inputs when you publish.
- **Dispatch target pinning**: a caller keeps the version of a target picked from the list that was published with the caller, until you publish the caller again.
- **Standalone triggers**: the trigger keeps the schedule settings and fixed input values.
- **Decisions**: a flag as a decision table with versions.
- **Evaluate Decision on every start**: the step runs in a run that an HTTP Endpoint, an Event, a schedule, a standalone trigger or **Dispatch Workflow** starts. *Not yet run by the default host.*

## Checks

- [ ] No script parses a settings object.
- [ ] No script searches a list for a key.
- [ ] A workflow reads each setting that it uses through a named function, or declares the setting as an input.
- [ ] No default of a variable contains an address.
- [ ] No default of a variable contains an id of another workflow, a tenant id or a party id.
- [ ] Each input with a fixed set of choices gets its value from a pick list.
- [ ] Each feature flag that changes the process is a path with a business question as its label.
- [ ] No setting that a script can read contains a secret.
- [ ] Each schedule is set on a trigger, and no script reads it.
- [ ] The description of the workflow lists the settings that it reads.
- [ ] The workflow can move to another environment without a change to its definition.
