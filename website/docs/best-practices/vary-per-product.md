---
id: vary-per-product
title: Vary behaviour per product or party
principles: [vary-by-data, diagram-is-the-procedure, routing-and-criteria-together, configuration-is-named]
capabilities: [decisions, evaluate-decision, activity-inputs, input-options, dispatch-workflow-computed-target, activity-definitions]
evidence: field
---

# Vary behaviour per product or party

## Problem

The same process serves several products or several parties. A new policy is requested in the same way for a car policy, a home policy and a travel policy. A result is reported in the same way to each intermediary. The steps are the same; some details differ: which fields are required, which calculation applies, which documents are sent, which address receives the message.

The quick way is a copy of the workflow per product. The copies are equal on the first day. Then a correction is made in one and not in the others, and after a year nobody can say which differences are intended. The second quick way is a switch on the product name at every point that differs. Adding a product then means finding every switch.

## Practice

**One process for all products. What differs per product is data in one place, read by the steps that need it.**

```mermaid
flowchart LR
    A[Receive application] --> B[Look up product rules]
    B -->|Known product| C[Check required details]
    B -->|Unknown product| R[Reject: product not offered]
    C --> D[Calculate premium]
    D --> E[Send documents for this product]
```

"Look up product rules" reads the product table once. The later steps take what they need from its result: the required details, the calculation to use, the document template. The diagram is the same for every product.

Choose the form by how much differs:

| What differs per product | Use |
|---|---|
| Values: a limit, a document template, a waiting period | A row per product in a product table; see [Make a business decision](decide.md) |
| How one technical step is done: which calculation, which template | An input of the activity, filled from the product table |
| A part of the procedure: other steps in another order | A sub-process per product, chosen by the product table and started with **Dispatch Workflow** |
| The whole procedure | A workflow per product. See rule 5 |

Five rules follow:

1. **One identifier per product, spelled one way.** It is chosen from a list, never typed. Every table, input and message uses that identifier.
2. **Look the product up once.** One step turns the identifier into the product's rules. No other step compares product names.
3. **An unknown product is a business answer.** The lookup has a path for it. It is not left to fail somewhere later.
4. **Adding a product changes data, not diagrams.** If a new product needs a diagram change, a difference is still drawn where it should be data.
5. **Copy a workflow only when the procedure differs.** A product whose steps, order and decisions are its own gets its own workflow, with a note that says why. Shared steps are still shared as reusable activities; see [Build a process from sub-processes](compose.md).

## In the workflow

1. List what differs per product, with a domain expert. Sort each difference into the table above.
2. Create the product table as a decision table. Its input is the product identifier. Its outputs are the values that differ, each with a type. Add one row per product, save test cases and publish it.
3. At the start of the process, add **Evaluate Decision** for the product table. Connect **Done** to the process, **NoMatch** to the path for an unknown product, and **Refused** as described on [Make a business decision](decide.md).
4. Bind later steps to fields of the result. Do not copy the fields into a variable each, and do not compare the product identifier again.
5. Where a technical step differs per product, bind the activity's input for that choice to the field from the table.
6. Where a product needs its own sub-process:
   - Build one workflow per variant. Give all variants the same inputs and the same outputs, because the caller passes and reads the same things whichever one runs.
   - Put the workflow's id in the product table as an output.
   - Add **Dispatch Workflow**, give the workflow to start as an expression that reads that field, and turn on **Wait for completion**.
   - Know what changes with a computed target: the workflow is chosen when the step runs, the version published at that moment runs, and nothing is checked at publication. An id that names no published workflow faults the step. Studio shows a warning that says this at the field and at every publication.
   - Take the id from the product table only, never from the request.
7. When there are two or three variants and they seldom change, a **Switch** on a field of the product rules with one Dispatch Workflow per variant, each picked from the list, is the alternative. Each target is then checked and pinned when the caller is published.

## Provided by the .NET engineer

| What | Why |
|---|---|
| The product list as a pick list on every activity input that takes a product | So the identifier is chosen and never typed |
| One source for that list, shared with the product table and with other systems | So a product has one identifier everywhere |
| Activities whose per-product behaviour is an input, with the allowed values as a pick list | So "which calculation" is a choice in the step and not a branch around it |
| The Decisions module enabled, with access for the owners of the product table | So adding a product is a change by its owner |
| A check, in the release procedure, that every workflow id in the product table is published | Because a computed target is not checked at publication |

Signs that something is missing:

- A script holds a list of product names or maps a product name to a key.
- Product names are typed into conditions.
- A workflow exists per product and each one only sets two constants and calls a shared workflow.

## Elsa 4 capabilities used

- **Decisions** and **Evaluate Decision**: a table with typed inputs and outputs, immutable published versions, saved test cases, and the outcomes Done, NoMatch and Refused.
- **Activity inputs with option lists**: a pick list on an input, fixed or supplied by the host.
- **Dispatch Workflow with a computed target**: an expression gives the id of the workflow to start. The target may be any workflow published in the tenant. The inputs are checked against the chosen workflow when the step runs.
- **Reusable activities**: the steps that every variant shares.

A workflow that is picked from the list in Dispatch Workflow keeps the version that was published when the caller was published. A computed target does not.

## Signs it is going wrong

- Several workflows have the same shape and differ in a few constants.
- The same switch on product appears in more than one workflow.
- A product is spelled in different ways in different conditions.
- A correction was made in one product's workflow and is absent in the others.
- A new product took changes in many diagrams.
- A branch for a product that is no longer sold is still in the diagram.

## Checks

- [ ] Every product has one identifier, and no condition or script contains a product name as text.
- [ ] The product is looked up in one step per process, and an unknown product has its own path.
- [ ] No two workflows differ only in constants.
- [ ] Every workflow that exists per product has a note that states how its procedure differs.
- [ ] Every Dispatch Workflow with a computed target takes the id from the product table and not from the request.
- [ ] All variants that one computed target can start have the same inputs and outputs.
- [ ] Every workflow id in the product table is published in every environment that uses the table.
