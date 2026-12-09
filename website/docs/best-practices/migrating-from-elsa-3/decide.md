---
id: migrate-decide
title: "Migrating from Elsa 3: business decisions"
practice: decide
---

# Migrating from Elsa 3: business decisions

The Elsa 4 practice is on [Make a business decision](../decide.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 had decisions and switches and no decision tables. Rules with more than one input therefore moved out of the diagram into whatever was at hand:

- a script that returns true or false;
- a data transformation that produces a flag;
- an external rules service or calculation engine that returns a numeric status;
- a database procedure;
- a settings object read in a script.

The diagram kept the routing: a decision or switch on the flag or the number.

In one analysed setup of 220 definitions:

- about 30 real business decisions were found. For most, the routing was visible in the diagram and the criteria were not;
- the criteria sat in five different kinds of places, and nothing in a diagram said which one to open;
- more than half of all decisions and switches in the diagrams tested a technical condition (success, status, empty), not business data;
- a four-eyes rule lived in a script, and an early `return` in that script disabled it without any change to the diagram;
- the same switch on product name appeared in six places, with the product spelled three ways;
- one branch condition was 1,623 characters long.

## How to recognise it

Search your export for:

- Decisions and switches whose condition reads a flag or a number that a script, transformation or service produced just before.
- Scripts that end in `return true`, `return false` or a comparison.
- Switches with numeric cases. List the numbers and what each means.
- The same list of case values in more than one definition.
- Conditions longer than one line.
- Settings or feature flags read inside a condition.

For each decision you find, record: the business question, the possible answers, where the criteria are, and who owns them. That list is worth having even before you migrate.

Separate the technical checks from the business decisions first. Most technical checks disappear with the practice on [Tell failure from rejection](fail-and-reject.md), and what remains is the real list.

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

Not every external rules service should become a table. A calculation engine stays an engine. What changes is how its answer enters the diagram: as named outcomes, not as a number.

## What the converter does

- FlowDecision converts to If. FlowSwitch and Switch convert to Switch; a mode given as an expression converts to match any with guarded conditions.
- Scripts and transformations that produce flags convert as scripts and activities. The converter does not turn them into decision tables.
- A script that reads configuration is refused unless the host registers the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the business decisions: question, answers, where the criteria are, owner | Process engineer, with a domain expert |
| Per decision choose the form: simple branch, decision table, or decision activity | Process engineer and .NET engineer |
| Enable the Decisions module and give the owners access | .NET engineer |
| Rebuild script and settings rules as tables, with test cases taken from known cases | Domain expert, with a process engineer |
| Build decision activities for engines and rules services, with named outcomes | .NET engineer |
| Replace repeated switches by the shared table or activity | Process engineer |

A sound order is: make the list, then move the decisions the business changes most often, because those gain most from being readable.
