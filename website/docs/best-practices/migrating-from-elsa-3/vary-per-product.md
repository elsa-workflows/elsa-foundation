# Migrating from Elsa 3: variation per product or party

The Elsa 4 practice is on [Vary behaviour per product or party](../vary-per-product.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 had no decision tables, so variation was built from what was there:

1. A copy of a workflow per product, per domain or per party. Each copy is then maintained on its own.
2. A switch on the product code that calls one small workflow per product. The small workflows set a few constants and call one shared workflow.
3. The same switch or decision on the product, repeated in every workflow that has a difference.
4. Product names typed into conditions and into mapping variables.
5. Settings per party, looked up by a script from a settings object.
6. A dispatch or execute step whose target id is read from configuration.

Shape 5 is close to the practice already: adding a party needs no diagram change.

In one analysed setup of 220 definitions:

- 15 definitions branched on the product, and adding a product meant changing at least six diagrams;
- four per-product workflows differed only in two keys and all called the same shared workflow;
- a similarity check found 29 pairs of near-duplicate definitions, 30 definitions in 11 groups;
- one product code was spelled with a different letter case than the other three in the same mapping;
- one product's copy of a persistence workflow called the create operation of another product, and the export could not say whether that was intended. In the same copy the messages of two faults were swapped. Another product's copy had kept the first product's step names;
- 3 call sites chose the workflow to start with an expression.

The intake of a transaction existed as three copies, one per domain, with the same skeleton: receive, read the caller's identity, set the correlation id, fetch schemas, validate, dispatch, answer "accepted". A comparison on 24 points found a few differences that were the reason for the copies: the path, the access policy, the schemas and the workflow to start. Among the others:

- a failed identity read was answered with an error in one copy; the other two had no path for it and sent no response;
- a failed schema fetch was answered with status 500 in one copy and with status 200 around a body that says 500 in the other two;
- one copy had no validation against the message standard at all;
- in one copy the per-item validation loop was switched off by replacing its list with an empty one, and its body read a variable that the definition does not declare;
- the steps ran in a different order in one copy;
- the context passed to the started process lacked two keys in one copy;
- a fourth copy, without an endpoint, replaced every schema by an empty one, so its validation always passed.

## How to recognise it

Search your export for:

- Definitions with the same name apart from a product, domain or party. Compare them step by step and list every difference.
- Near-duplicates: compare the sets of expressions of every pair of definitions.
- Switches and decisions whose condition reads a product code or a party id. List where each occurs.
- Product names as text in conditions, scripts and variable defaults. List the spellings.
- Small workflows that only set constants and call another workflow.
- Dispatch Workflow and Execute Workflow with an expression as the target.
- Scripts that look up settings by product or party.

For each group of copies, mark every difference as intended or drift. Intended differences become columns of the product table. Drift is a list of defects to decide on before you merge the copies.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| A copy per product with the same steps | One workflow and a product table |
| Per-product workflow that sets constants and calls a shared one | A row in the product table |
| The same product switch in several workflows | One lookup of the product rules at the start |
| Product name typed into a condition | One identifier from a pick list |
| Per-party settings read by a script | Rows in a table, or a named settings function; see [configuration](../configuration.md) |
| Dispatch with a target read from configuration | For a few variants that seldom change: a Switch with one Dispatch Workflow per variant, each target picked from the list. For many or often-changing variants: Dispatch Workflow with a computed target, the id taken from the product table |
| A copy with a truly different procedure | Its own workflow, with shared steps as reusable activities |

## What the converter does

- Each copy converts as its own workflow or reusable activity. The converter does not compare or merge definitions.
- Switches and decisions on the product convert as they are.
- Dispatch Workflow and Execute Workflow with an expression as the target convert, with a warning (`ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`). Elsa 4 chooses the workflow and its version when the step runs and checks nothing at publication. The migration report lists these steps under `computedTargets`. An empty target expression is refused (`ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`).
- A bulk dispatch with a computed target converts with its own warning (`ELS3-BEHAVIOUR-BULK-DISPATCH-TARGET-COMPUTED`): each started workflow gets every member of its item.
- A script that reads settings is refused unless the host registers the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Find the groups of copies and list every difference per group | Workflow engineer |
| Mark each difference as intended or drift; decide each drift | Workflow engineer, with a domain expert |
| Agree one identifier per product and party, and its source | Domain expert and the platform team |
| Build the product table from the intended differences, with test cases | Domain expert, with a workflow engineer |
| Provide the pick list and the activities whose behaviour is an input | Platform team |
| Merge each group of copies into one workflow that reads the table | Workflow engineer |
| For each computed target: replace it by a Switch with targets picked from the list when there are a few variants; otherwise take the id from the product table | Workflow engineer |
| For each computed target that stays: check in the pipeline that every id in the product table is published | Workflow engineer and the platform team |

A sound order is: compare before you convert, because drift is easier to read in the original, then merge group by group, starting with the copies that changed most often.
