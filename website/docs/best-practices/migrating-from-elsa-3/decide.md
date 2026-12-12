# Migrating from Elsa 3: business decisions

The Elsa 4 practice is on [Make a business decision](../decide.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

Elsa 3 had decisions and switches, but no decision tables. So teams moved rules with more than one input out of the diagram, into a place that was available:

- a script that returns true or false;
- a data transformation that produces a flag;
- an external rules service or calculation engine that returns a numeric status;
- a database procedure;
- a settings object that a script reads.

The diagram kept the routing: a decision or switch on the flag or the number.

In one analysed setup of 220 definitions:

- the analysis found about 30 real business decisions. For most of them, the diagram showed the routing but not the criteria;
- the criteria were in five different kinds of places. Nothing in a diagram showed which place to open;
- more than half of all decisions and switches in the diagrams tested a technical condition (success, status, empty), not business data;
- a script contained a four-eyes rule. An early `return` in that script stopped the rule, and the diagram did not change;
- the same switch on product name was in six places, with three spellings of the product;
- one branch condition was 1,623 characters long.

## How to recognise it

Search your export for:

- Decisions and switches whose condition reads a flag or a number that a script, transformation or service produced directly before.
- Scripts that end in `return true`, `return false` or a comparison.
- Switches with numeric cases. List the numbers and what each number means.
- The same list of case values in more than one definition.
- Conditions longer than one line.
- Settings or feature flags read inside a condition.

For each decision that you find, record: the business question, the possible answers, where the criteria are, and who owns them. This list is useful also before you migrate.

First, separate the technical checks from the business decisions. Most technical checks go away with the practice on [Tell failure from rejection](../fail-and-reject.md). What remains is the real list.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| FlowDecision | If |
| FlowSwitch and Switch | Switch, match first or match any |
| Script or transformation that yields a flag, then a decision on it | A decision table, evaluated with Evaluate Decision |
| Rules service that returns a numeric status, then a switch on the number | A decision activity with the answers as named outcomes |
| The same switch repeated in several definitions | One table or one activity, used in each place |
| Rule switched off by a flag in a script | A new version of the decision table |
| Rules in settings | Rows in a decision table |

Not every external rules service must become a table. A calculation engine stays an engine. The change is how its answer comes into the diagram: as named outcomes, not as a number.

## What the converter does

- The converter changes FlowDecision into If. It changes FlowSwitch and Switch into Switch. It changes a mode given as an expression into match any with guarded conditions.
- The converter changes scripts and transformations that produce flags into scripts and activities. It does not change them into decision tables.
- If the host does not register the function, the converter refuses a script that reads configuration (`ELS3-JS-HOST-FUNCTION-MISSING`).
- The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the business decisions: question, answers, where the criteria are, owner | Workflow engineer, with a domain expert |
| For each decision, choose the form: simple branch, decision table, or decision activity | Workflow engineer and the platform team |
| Enable the Decisions module. Give the owners access | Platform team |
| Make tables from the rules in scripts and settings. Take the test cases from known cases | Domain expert, with a workflow engineer |
| Build decision activities for engines and rules services, with named outcomes | Platform team |
| Replace repeated switches with the shared table or activity | Workflow engineer |

A sound order is:

1. Make the list.
2. Move the decisions that the business changes most often. These decisions get the most value from a readable form.
