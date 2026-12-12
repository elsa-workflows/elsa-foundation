# Migrating from Elsa 3: failure and rejection

The Elsa 4 practice is on [Tell failure from rejection](../fail-and-reject.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

In Elsa 3, a workflow used as an activity often reported its result in three ways at the same time:

1. Two outcomes, Success and Fail.
2. An output object with a success flag, a status code and a list of errors.
3. A Fault, or a dispatch to a separate "incident" workflow. Depending on a setting, that workflow logs or faults.

Callers could not trust one of them, so they checked again. After each call came these steps:

- a decision on the flag;
- a block that builds an error object;
- a dispatch to the incident workflow;
- a Complete with Fail;
- a join.

A business rejection went on the same path as a technical failure. Only a code inside the message showed the difference.

In one analysed setup of 220 definitions:

- 15.6% of all activities signalled errors;
- the largest definition had 169 activities for about 6 business steps. It contained 16 copies of the same error block;
- 86 of 100 dispatches went to one incident workflow. This workflow did what the incident strategy of the workflow already does. Only 4 definitions set the strategy;
- 41 of 293 HTTP responses had a status that was different from what their body said;
- one definition declared a Fail outcome that no path ever completed with;
- the caller got a server error for a rejected application.

## How to recognise it

Search your export for:

- Reusable definitions with an outcome named Fail, Failed or Error.
- Outputs or variables named success, has errors, status code or error config.
- A decision directly after a call whose condition reads one of those.
- A definition that many others dispatch to and that only logs or faults.
- Complete activities with a Fail outcome, and how many each definition has.
- Hand-written HTTP responses with an error status, and how many each endpoint has.
- Fault activities, grouped by code and category. Many combinations that are almost the same show copying.

Then, for each failing path, answer one question: is this a business answer or a repair job? Mark it. The marks are the migration plan for this page.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Success and Fail outcomes plus an error object | Business outcomes only. A failure is a fault |
| Decision on the success flag after each call | Gone |
| Dispatch to an incident workflow | The incident strategy of the workflow. A report "Could not be handled" only at the boundary of the process, where the caller must know |
| Copied error block per step | Gone. One Fault with code and category where the sub-process itself detects a failure |
| Rejection carried as a status code in the message | A declared outcome with a business name |
| Hand-written error response per branch | The fixed mapping of the endpoint for failures. Hand-written responses for business answers only |
| Manual undo on some failure paths | A compensation scope |

## What the converter does

- The converter changes Fault into Fault with the same code, message, category and fault type.
- The converter changes Complete. It checks the outcomes against what the reusable activity declares.
- The converter changes the built-in incident strategies. It refuses a custom strategy (`ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED`).
- The converter keeps the error blocks, flags and incident dispatches as they are. The conversion does not apply the practice.
- The converter can refuse an explicit join after parallel failure paths (`ELS3-ACTIVITY-GRAPH-JOIN-UNSUPPORTED`). If you remove the failure paths first, most of these joins go away.

## Plan items

| Item | Owner |
|---|---|
| Mark every failing path as business answer or repair job | Workflow engineer, with a domain expert |
| Agree the list of fault codes and categories | Platform team and workflow engineer |
| For each reusable definition: replace Fail with named business outcomes. Change repair jobs into faults | Workflow engineer |
| Choose the incident strategy for each workflow. Remove the incident workflow | Workflow engineer |
| Remove success checks and error blocks at the call sites | Workflow engineer |
| Examine every endpoint: the endpoint answers failures, the workflow gives business answers | Workflow engineer |
| Find writes that need an undo. Give their activities a compensation | Platform team |

A sound order is from the bottom up. Change a reusable definition and its call sites together. Start with the definitions that have the most calls.
