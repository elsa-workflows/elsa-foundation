# Vary behaviour per product or party

## Problem

The same process serves several products or several parties. For example, a customer requests a new policy in the same way for a car policy, a home policy and a travel policy. The process reports a result in the same way to each intermediary. The steps are the same. Some details differ: the required fields, the calculation, the documents that the process sends, the address that receives the message.

The quick way is a copy of the workflow per product. On the first day, the copies are equal. Then someone makes a correction in one copy and not in the others. After a year, nobody can say which differences are on purpose.

The second quick way is a switch on the product name at every point that differs. Then, to add a product, you must find every switch. A product with two spellings takes the wrong path.

## What Elsa 4 does for you

- Decision tables hold one row per product, with typed outputs, saved test cases and published versions that do not change.
- An activity input can offer a pick list, so that a person chooses a product and does not type it.
- **Dispatch Workflow** checks the inputs of a target picked from the list when you publish the caller.
- A [reusable activity](../glossary.md#reusable-activity) shares steps between workflows.

Elsa does not do this for you: Elsa does not compare two different workflows. It does not report copies that become different.

## Practice

**One process for all products. What differs per product is data in one place, and the steps that need the data read it.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive application] --> B[Look up product rules]
    B -->|Known product| C[Check required details]
    B -->|Unknown product| R[Reject: product not offered]
    C --> D[Calculate premium]
    D --> E[Send documents for this product]
```

"Look up product rules" reads the product table once. The later steps take what they need from its result: the required details, the calculation to use, the document template. The diagram is the same for every product.

| What differs per product | Use |
|---|---|
| Values: a limit, a document template, a waiting period | A row per product in a product table; see [Make a business decision](decide.md) |
| How the process does one technical step: which calculation, which template | An input of the activity, filled from the product table |
| A part of the procedure, in a few variants that seldom change | A **Switch** on a field of the product rules, with one **Dispatch Workflow** per variant, each target picked from the list |
| A part of the procedure, in many variants or variants that change often | One **Dispatch Workflow** with a computed target, the id taken from the product table |
| The whole procedure | A workflow per product. See rule 6 |

## Why

- **Copies become different.** A correction in one copy and not in the others becomes a difference that nobody intended.
- **A product added as data needs no diagram change.** A product added as a path needs a change in every diagram that has the path.
- **A chosen identifier has one spelling.** A product chosen from a list has the same spelling in every table, input and message.
- **A target picked from the list is safe at publication.** The host checks and pins the target when you publish the caller. The caller keeps that version until you publish the caller again.
- **A computed target is not.** The host does not check or pin it at publication. The step runs the version that is published at the moment that the step runs. If the id names no published workflow, the step faults. Use a computed target only when a list of variants in the diagram would be long or would change often. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Rules

1. **One identifier per product, spelled one way.** A person chooses it from a list and never types it. Every table, input and message uses that identifier.
2. **Get the product rules once.** One step changes the identifier into the rules of the product. No other step compares product names.
3. **An unknown product is a business answer.** The lookup has a path for it. The unknown product does not fail somewhere later.
4. **A new product changes data, not diagrams.** If a new product needs a diagram change, the diagram still draws a difference that should be data. The exception is a new variant of a sub-process behind a Switch.
5. **Pick the workflow of a variant from the list.** For a few variants that seldom change, the default is a Switch with one Dispatch Workflow per variant. Compute the target from the product table only for many variants or for variants that change often. The id in the table is then data that the business owns. Someone chooses the id from the list of published workflows when they make the row. Nobody types the id into the workflow, and the workflow never takes it from the request.
6. **Copy a workflow only when the procedure differs.** A product whose steps, order and decisions are its own gets its own workflow, with a note that says why. Reusable activities still contain the steps that the workflows share; see [Build a process from sub-processes](compose.md).

## In the workflow

1. With a domain expert, list what differs per product. Sort each difference into the table above.
2. Create the product table as a decision table. Its input is the product identifier. Its outputs are the values that differ, each with a type. Add one row per product. Save test cases. Publish the table.
3. At the start of the process, add **Evaluate Decision** for the product table. Connect **Done** to the process. Connect **NoMatch** to the path for an unknown product. Connect **Refused** as [Make a business decision](decide.md) describes.
4. Bind later steps to fields of the result. Do not copy each field into a variable. Do not compare the product identifier again.
5. If a technical step differs per product, bind the activity input for that choice to the field from the table.
6. If a product needs its own sub-process:
   - Build one workflow per variant. Give all variants the same inputs and the same outputs. The caller passes and reads the same things, whichever variant runs.
   - For a few variants that seldom change: add a **Switch** on a field of the product rules. Add one **Dispatch Workflow** per case. Pick each target from the list. Enable **Wait For Completion**.
   - For many variants, or variants that change often: put the workflow id in the product table as an output. Add one **Dispatch Workflow**. Give the workflow to start as an expression that reads that field. Enable **Wait For Completion**. Studio shows a warning at the field and at every publication: the host does not check the target. In the description of the step, say why you compute the target.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| The product list as a pick list on every activity input that takes a product | Pick list | A person types a product name into a condition or an input |
| One source for that list, shared with the product table and with other systems | Agreement | A product has different spellings in different places, or a script maps a product name to a key |
| Activities whose per-product behaviour is an input, with the allowed values as a pick list | Activity | A Switch around a step chooses how the process does that step |
| Access to the product table for its owners | Permission | A new product needs the platform team |
| The published workflows as a list, offered when someone makes a row of the product table | Pick list | A person types a workflow id into the product table by hand |
| A check that every workflow id in the product table is published in every environment that uses the table | Check in the pipeline | A product table holds workflow ids for a computed Dispatch Workflow target |

## Elsa 4 capabilities used

- **Decisions** and **[Evaluate Decision](../reference/activities/decisions/evaluate-decision.md)**: a table with typed inputs and outputs and saved test cases. A published version does not change. Its outcomes are Done, NoMatch and Refused.
- **Evaluate Decision on every start**: the step runs in a run that an HTTP Endpoint, an Event, a schedule, a standalone trigger or **Dispatch Workflow** starts. *Not yet run by the default host.*
- **Input options**: a pick list on an input, fixed or supplied by the host.
- **[Switch](../reference/activities/control-flow/switch.md)**: one path per case of a field.
- **[Dispatch Workflow with a target picked from the list](../reference/activities/runtime/dispatch-workflow.md)**: the host checks the inputs of the target when you publish the caller.
- **Dispatch target pinning**: a caller keeps the version of a target picked from the list that was published with the caller, until you publish the caller again.
- **[Dispatch Workflow with a computed target](../reference/activities/runtime/dispatch-workflow.md)**: an expression gives the id of the workflow to start. The host does not check its inputs at publication. It checks them when the step runs, and faults the step if they do not fit. Keep the inputs of each possible target compatible. See [Change a running process](change-a-running-process.md).
- **Reusable activities**: the steps that every variant shares.

## Checks

- [ ] No condition or script contains a product name as text.
- [ ] Every activity input that takes a product offers a pick list.
- [ ] Each process finds the product in one step.
- [ ] The product lookup has its own path for an unknown product.
- [ ] No Switch on the product appears in more than one workflow.
- [ ] No two workflows differ only in constants.
- [ ] Every workflow that exists per product has a note that states how its procedure differs.
- [ ] Every Dispatch Workflow has a target from the list, or a description that says why the step computes the target.
- [ ] Every Dispatch Workflow with a computed target takes the id from the product table.
- [ ] No Dispatch Workflow computes its target from the request.
- [ ] All variants that one computed target can start have the same inputs and outputs.
- [ ] Every workflow id in the product table is published in every environment that uses the table.
