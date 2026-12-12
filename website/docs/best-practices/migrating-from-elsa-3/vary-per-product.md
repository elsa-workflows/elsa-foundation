# Migrating from Elsa 3: variation per product or party

The Elsa 4 practice is on [Vary behaviour per product or party](../vary-per-product.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 had no decision tables. So teams made variation from what was available:

1. A copy of a workflow for each product, domain or party. Then each copy has its own maintenance.
2. A switch on the product code that calls one small workflow for each product. The small workflows set a few constants and call one shared workflow.
3. The same switch or decision on the product, repeated in each workflow that has a difference.
4. Product names typed into conditions and into mapping variables.
5. Settings for each party, that a script reads from a settings object.
6. A dispatch or execute step that reads its target id from configuration.

Shape 5 is already close to the practice: a new party needs no change to a diagram.

In one analysed setup of 220 definitions:

- 15 definitions branched on the product. A new product needed changes to at least six diagrams;
- four product workflows differed only in two keys, and all of them called the same shared workflow;
- a similarity check found 29 pairs of near-duplicate definitions: 30 definitions in 11 groups;
- one product code had a different letter case than the other three in the same mapping;
- the copy of a persistence workflow for one product called the create operation of another product. The export could not say if that was intended. In the same copy, the messages of two faults were swapped. The copy for another product still had the step names of the first product;
- 3 steps selected the workflow to start with an expression.

The intake of a transaction existed as three copies, one for each domain. All three had the same skeleton: receive, read the identity of the caller, set the correlation id, get schemas, validate, dispatch, answer "accepted". A comparison on 24 points found a few differences that were the reason for the copies. These were the path, the access policy, the schemas and the workflow to start. The other differences were these:

- one copy answered a failed identity read with an error. The other two copies had no path for it and sent no response;
- one copy answered a failed schema read with status 500. The other two answered with status 200 around a body that says 500;
- one copy had no validation against the message standard;
- in one copy, an empty list replaced the list of the validation loop for each item, so that loop never ran. Its body read a variable that the definition does not declare;
- in one copy, the steps ran in a different order;
- in one copy, the context given to the started workflow did not have two keys;
- a fourth copy, without an endpoint, replaced each schema with an empty one. So its validation always passed.

## How to recognise it

Search your export for:

- Definitions with the same name apart from a product, domain or party. Compare them step by step, and list each difference.
- Near-duplicates: compare the sets of expressions of each pair of definitions.
- Switches and decisions whose condition reads a product code or a party id. List where each one happens.
- Product names as text in conditions, scripts and variable defaults. List the spellings.
- Small workflows that only set constants and call another workflow.
- Dispatch Workflow and Execute Workflow with an expression as the target.
- Scripts that read settings by product or party.

For each group of copies, mark each difference as intended or drift. Intended differences become columns of the product table. Drift is a list of defects. Decide on each defect before you merge the copies.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| A copy for each product, with the same steps | One workflow and a product table |
| Product workflow that sets constants and calls a shared workflow | A row in the product table |
| The same product switch in several workflows | One read of the product rules at the start |
| Product name typed into a condition | One identifier from a pick list |
| Settings for each party that a script reads | Rows in a table, or a named settings function; see [configuration](../configuration.md) |
| Dispatch with a target from configuration | For a few variants that seldom change: a Switch with one Dispatch Workflow for each variant, each target selected from the list. For many variants, or variants that change often: Dispatch Workflow with a computed target, with the id from the product table |
| A copy with a truly different procedure | Its own workflow, with shared steps as reusable activities |

## What the converter does

- Each copy converts as its own workflow or reusable activity. The converter does not compare or merge definitions.
- Switches and decisions on the product convert without change.
- Dispatch Workflow and Execute Workflow with an expression as the target convert with a warning (`ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`). Elsa 4 selects the workflow and its version when the step runs. It checks nothing when you publish. The migration report lists these steps under `computedTargets`. The converter refuses an empty target expression (`ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`).
- A bulk dispatch with a computed target converts with its own warning (`ELS3-BEHAVIOUR-BULK-DISPATCH-TARGET-COMPUTED`). Each started workflow gets all members of its item.
- The converter refuses a script that reads settings, if the host does not register the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Find the groups of copies, and list each difference for each group | Workflow engineer |
| Mark each difference as intended or drift; decide on each drift | Workflow engineer, with a domain expert |
| Agree one identifier for each product and party, and its source | Domain expert and the platform team |
| Make the product table from the intended differences, with test cases | Domain expert, with a workflow engineer |
| Supply the pick list, and the activities whose behaviour is an input | Platform team |
| Merge each group of copies into one workflow that reads the table | Workflow engineer |
| For each computed target: if there are a few variants, replace it with a Switch with targets selected from the list. If not, take the id from the product table | Workflow engineer |
| For each computed target that stays: in the pipeline, check that each id in the product table is published | Workflow engineer and the platform team |

A sound order is:

1. Compare the copies before you convert them. Drift is easier to read in the original.
2. Merge the copies, one group at a time. Start with the copies that changed most often.
