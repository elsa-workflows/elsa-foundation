---
id: migrate-compose
title: "Migrating from Elsa 3: sub-processes"
practice: compose
---

# Migrating from Elsa 3: sub-processes

The Elsa 4 practice is on [Build a process from sub-processes](../compose.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3 a workflow marked "usable as activity" was the only way for a process engineer to reuse anything. It was therefore used for two different things:

1. Business sub-processes: "handle the policy request", "pre-process the claim".
2. Technical capabilities that the toolbox did not have: run a transformation, run a query, call a plugin, report an error.

Both looked the same in the toolbox. Both took the whole message and a context object as input and returned them as output. Most declared the outcomes Success and Fail. Callers unwrapped the result through several levels before using it.

Work that needed its own run was started with Dispatch Workflow, mostly without waiting, or with Execute Workflow.

In one analysed setup of 220 definitions:

- 116 definitions were usable as activity, and 144 definitions called another one, at 373 call sites;
- the three most-called reusable definitions were technical wrappers, with 31, 23 and 21 calling definitions;
- the longest call chain was 12 definitions deep;
- 139 of the 149 declared outcomes were named Success or Fail; 485 Set Output activities in 98 definitions carried results back;
- 100 dispatches, 8 Execute Workflow calls and 6 bulk dispatches made up the rest of the 487 call sites; 86 of the dispatches went to one error-reporting workflow;
- "auto-update consuming workflows" was on for 106 definitions; 220 of the 373 call sites carried a pinned version, and 4 of those pointed to a version other than the one in the export.

## How to recognise it

Search your export for:

- Definitions marked usable as activity. For each, count its callers and read its inputs, outputs and outcomes.
- Reusable definitions with a technical name, no decision in the body and many callers. These are missing activities.
- Inputs and outputs typed Object that carry the whole request or a context object.
- Outcomes named Success and Fail. See [failure and rejection](fail-and-reject.md).
- Expressions in callers that unwrap a result through several levels.
- Dispatch Workflow and Execute Workflow call sites: the target, whether it waits, and whether anything reads the result.
- The call graph. Find the longest chains and the levels that have one step.
- A Finish activity or a trigger inside a reusable definition.
- The auto-update setting per reusable definition.

Sort the reusable definitions into two lists: business sub-processes and technical wrappers. The second list is the work for the .NET engineer.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Workflow usable as activity, a business sub-process | A reusable activity with typed inputs, outputs and business outcomes |
| Workflow usable as activity, a technical wrapper | An activity provided by the .NET engineer; the wrapper is removed |
| The whole message and a context object in and out | The values the sub-process uses and produces |
| Execute Workflow | Dispatch Workflow that waits for completion |
| Dispatch Workflow without waiting | Dispatch Workflow; the outcome is Dispatched |
| A body that reads a variable of its caller | An input of the reusable activity |
| Finish inside a reusable workflow | Complete with an outcome; the caller decides whether the process ends |
| Auto-update of consuming workflows | Callers stay on their version; an upgrade plan moves them |

## What the converter does

- A workflow marked usable as activity imports as a reusable activity. Its incident strategy and activation strategy are not read; the calling workflow's apply.
- Complete converts; its outcome is checked against what the definition declares. An outcome that no Complete reaches is dropped from the contract (`ELS3-BEHAVIOUR-OUTCOME-UNREACHED`); one that a Complete names without a declaration is declared (`ELS3-BEHAVIOUR-OUTCOME-UNDECLARED`).
- Set Output of a declared output converts. A name the definition does not declare is refused (`ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT`).
- Finish in a reusable body is refused (`ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED`). A body that starts from a trigger is refused (`ELS3-REUSABLE-UNSUPPORTED-START-TRIGGER`).
- A caller's inputs and variables are not visible in a converted body. Pass what the body needs as an input before you export.
- Dispatch Workflow and Execute Workflow both become Dispatch Workflow. Execute Workflow always waits and is durable (`ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE`). The old Done connection maps to Dispatched, Completed and Faulted; Cancelled and DispatchFailed stay unconnected.
- An input the target does not declare is refused when the input map is literal (`ELS3-ACTIVITY-DISPATCH-INPUT-UNDECLARED`), and warned about when an expression builds it (`ELS3-BEHAVIOUR-DISPATCH-INPUT-NAMES`).
- Auto-update converts with a warning (`ELS3-BEHAVIOUR-CONSUMERS-PINNED`).
- Technical wrappers convert as reusable activities. Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Sort reusable definitions into business sub-processes and technical wrappers | Process engineer and .NET engineer |
| Build an activity for each technical wrapper and replace its call sites | .NET engineer, then process engineer |
| Per business sub-process: name it, narrow its inputs and outputs, give it business outcomes | Process engineer, with a domain expert |
| Remove levels that add no business meaning | Process engineer |
| Per dispatch: decide reusable activity or separate workflow, and whether the caller waits | Process engineer |
| Remove Finish and triggers from reusable bodies before export | Process engineer |
| Agree how callers are upgraded now that they stay on their version | Process engineer and .NET engineer |

A sound order is: replace the technical wrappers first, because that shortens every chain, then reshape the business sub-processes from the innermost outward together with their call sites.
