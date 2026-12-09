---
id: migrate-fail-and-reject
title: "Migrating from Elsa 3: failure and rejection"
practice: fail-and-reject
---

# Migrating from Elsa 3: failure and rejection

The Elsa 4 practice is on [Tell failure from rejection](../fail-and-reject.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3 a workflow used as an activity commonly reported its result in three ways at once:

1. Two outcomes, Success and Fail.
2. An output object with a success flag, a status code and a list of errors.
3. A Fault, or a dispatch to a separate "incident" workflow that logs or faults depending on a setting.

Callers could not rely on one of them, so they checked again. After each call came a decision on the flag, a block that builds an error object, a dispatch to the incident workflow, a Complete with Fail, and a join. A business rejection travelled the same path as a technical failure, told apart only by a code inside the message.

In one analysed setup of 220 definitions:

- 15.6% of all activities signalled errors;
- the largest definition had 169 activities for about 6 business steps, and held 16 copies of the same error block;
- 86 of 100 dispatches went to one incident workflow, which did what the workflow's incident strategy already does. The strategy was set on 4 definitions;
- 41 of 293 HTTP responses had a status that contradicted their body;
- one definition declared a Fail outcome that no path ever completed with;
- a rejected application was reported to the caller as a server error.

## How to recognise it

Search your export for:

- Reusable definitions with an outcome named Fail, Failed or Error.
- Outputs or variables named success, has errors, status code or error config.
- A decision directly after a call whose condition reads one of those.
- A definition that many others dispatch to and that only logs or faults.
- Complete activities with a Fail outcome, and how many each definition has.
- HTTP responses with an error status written by hand, and how many each endpoint has.
- Fault activities, grouped by code and category. Many near-identical combinations point to copying.

Then, per failing path, answer one question: is this a business answer or a repair job? Mark it. The marks are the migration plan for this page.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Success and Fail outcomes plus an error object | Business outcomes only; a failure is a fault |
| Decision on the success flag after each call | Gone |
| Dispatch to an incident workflow | The workflow's incident strategy |
| Copied error block per step | Gone; one Fault with code and category where the sub-process itself detects a failure |
| Rejection carried as a status code in the message | A declared outcome with a business name |
| Hand-written error response per branch | The endpoint's fixed mapping for failures; hand-written responses for business answers only |
| Manual undo on some failure paths | A compensation scope |

## What the converter does

- Fault converts to Fault with the same code, message, category and fault type.
- Complete converts; its outcomes are checked against what the reusable activity declares.
- The built-in incident strategies convert. A custom strategy is refused (`ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED`).
- The error blocks, flags and incident dispatches convert as they are. Converting does not apply the practice.
- An explicit join after parallel failure paths can be refused (`ELS3-ACTIVITY-GRAPH-JOIN-UNSUPPORTED`). Removing the failure paths first removes most of these joins.

## Plan items

| Item | Owner |
|---|---|
| Mark every failing path as business answer or repair job | Process engineer, with a domain expert |
| Agree the list of fault codes and categories | .NET engineer and process engineer |
| Per reusable definition: replace Fail with named business outcomes; turn repair jobs into faults | Process engineer |
| Choose the incident strategy per workflow and remove the incident workflow | Process engineer |
| Remove success checks and error blocks at the call sites | Process engineer |
| Review every endpoint: failures answered by the endpoint, business answers by the workflow | Process engineer |
| Find writes that need undoing and give their activities a compensation | .NET engineer |

A sound order is bottom-up: change a reusable definition and its call sites together, starting with the ones called most.
