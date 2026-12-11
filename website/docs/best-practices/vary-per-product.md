# Vary behaviour per product or party

## Problem

The same process serves several products or several parties. A new policy is requested in the same way for a car policy, a home policy and a travel policy. A result is reported in the same way to each intermediary. The steps are the same; some details differ: which fields are required, which calculation applies, which documents are sent, which address receives the message.

The quick way is a copy of the workflow per product. The copies are equal on the first day. Then a correction is made in one and not in the others, and after a year nobody can say which differences are intended.

The second quick way is a switch on the product name at every point that differs. Adding a product then means finding every switch, and a product spelled in two ways takes the wrong branch.

## What you get without doing anything

- Decision tables hold one row per product, with typed outputs, saved test cases and published versions that do not change.
- An activity input can offer a pick list, so a product is chosen and not typed.
- **Dispatch Workflow** checks and pins a target picked from the list when the caller is published.
- A [reusable activity](../glossary.md#reusable-activity) shares steps between workflows.

Not done for you: Elsa does not compare workflows. Copies that drift apart are not reported.

## Practice

**One process for all products. What differs per product is data in one place, read by the steps that need it.**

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
| How one technical step is done: which calculation, which template | An input of the activity, filled from the product table |
| A part of the procedure, in a few variants that seldom change | A **Switch** on a field of the product rules, with one **Dispatch Workflow** per variant, each target picked from the list |
| A part of the procedure, in many variants or variants that change often | One **Dispatch Workflow** with a computed target, the id taken from the product table |
| The whole procedure | A workflow per product. See rule 6 |

## Why

- **Copies drift.** A correction made in one copy and not in the others becomes a difference nobody intended.
- **A product added as data needs no diagram change.** A product added as a branch needs a change in every diagram that has the branch.
- **One identifier cannot be misspelled.** A product chosen from a list is spelled the same way in every table, input and message.
- **A target picked from the list is safe at publication.** It is checked and pinned when the caller is published. The caller keeps that version until it is published again.
- **A computed target is not.** It is not checked or pinned at publication. The step runs the version that is published at the moment it runs, and an id that names no published workflow faults the step. Use it only when a list of variants in the diagram would be long or change often. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Rules

1. **One identifier per product, spelled one way.** It is chosen from a list, never typed. Every table, input and message uses that identifier.
2. **Look the product up once.** One step turns the identifier into the product's rules. No other step compares product names.
3. **An unknown product is a business answer.** The lookup has a path for it. It is not left to fail somewhere later.
4. **Adding a product changes data, not diagrams.** If a new product needs a diagram change, a difference is still drawn where it should be data. The exception is a new variant of a sub-process behind a Switch.
5. **Pick a variant's workflow from the list.** For a few variants that seldom change, a Switch with one Dispatch Workflow per variant is the default. Compute the target from the product table only for many or often-changing variants. Then the id in the table is data owned by the business, chosen from the list of published workflows when the row is made, never typed into the workflow and never taken from the request.
6. **Copy a workflow only when the procedure differs.** A product whose steps, order and decisions are its own gets its own workflow, with a note that says why. Shared steps are still shared as reusable activities; see [Build a process from sub-processes](compose.md).

## In the workflow

1. List what differs per product, with a domain expert. Sort each difference into the table above.
2. Create the product table as a decision table. Its input is the product identifier. Its outputs are the values that differ, each with a type. Add one row per product, save test cases and publish it.
3. At the start of the process, add **Evaluate Decision** for the product table. Connect **Done** to the process, **NoMatch** to the path for an unknown product, and **Refused** as described on [Make a business decision](decide.md).
4. Bind later steps to fields of the result. Do not copy the fields into a variable each, and do not compare the product identifier again.
5. Where a technical step differs per product, bind the activity's input for that choice to the field from the table.
6. Where a product needs its own sub-process:
   - Build one workflow per variant. Give all variants the same inputs and the same outputs, because the caller passes and reads the same things whichever one runs.
   - For a few variants that seldom change: add a **Switch** on a field of the product rules, and one **Dispatch Workflow** per case. Pick each target from the list and turn on **Wait for completion**.
   - For many variants, or variants that change often: put the workflow's id in the product table as an output. Add one **Dispatch Workflow**, give the workflow to start as an expression that reads that field, and turn on **Wait for completion**. Studio shows a warning at the field and at every publication that the target is not checked. Say in the step's description why the target is computed.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| The product list as a pick list on every activity input that takes a product | Pick list | A product name is typed into a condition or an input |
| One source for that list, shared with the product table and with other systems | Agreement | A product is spelled in different ways in different places, or a script maps a product name to a key |
| Activities whose per-product behaviour is an input, with the allowed values as a pick list | Activity | A Switch around a step chooses how that step is done |
| Access to the product table for its owners | Permission | Adding a product needs the platform team |
| The published workflows offered as a list when a row of the product table is made | Pick list | A workflow id in the product table is typed by hand |
| A check that every workflow id in the product table is published in every environment that uses the table | Check in the pipeline | A product table holds workflow ids for a computed Dispatch Workflow target |

## Elsa 4 capabilities used

- **Decisions** and **Evaluate Decision**: a table with typed inputs and outputs, published versions that do not change, saved test cases, and the outcomes Done, NoMatch and Refused.
- **Input options**: a pick list on an input, fixed or supplied by the host.
- **[Switch](../reference/activities/control-flow/switch.md)**: one path per case of a field.
- **[Dispatch Workflow with a target picked from the list](../reference/activities/runtime/dispatch-workflow.md)**: the target is checked and pinned when the caller is published.
- **[Dispatch Workflow with a computed target](../reference/activities/runtime/dispatch-workflow.md)**: an expression gives the id of the workflow to start. The inputs are checked against the chosen workflow when the step runs.
- **Reusable activities**: the steps that every variant shares.

## Checks

- [ ] No condition or script contains a product name as text.
- [ ] Every activity input that takes a product offers a pick list.
- [ ] The product is looked up in one step per process.
- [ ] The product lookup has its own path for an unknown product.
- [ ] No Switch on the product occurs in more than one workflow.
- [ ] No two workflows differ only in constants.
- [ ] Every workflow that exists per product has a note that states how its procedure differs.
- [ ] Every Dispatch Workflow target is picked from the list, or the step's description says why it is computed.
- [ ] Every Dispatch Workflow with a computed target takes the id from the product table.
- [ ] No Dispatch Workflow target is computed from the request.
- [ ] All variants that one computed target can start have the same inputs and outputs.
- [ ] Every workflow id in the product table is published in every environment that uses the table.
