# Migrating from Elsa 3: sub-processes

The Elsa 4 practice is on [Build a process from sub-processes](../compose.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

In Elsa 3, a workflow marked "usable as activity" was the only way for a workflow engineer to use anything again. So teams used it for two different things:

1. Business sub-processes: "process the policy request", "pre-process the claim".
2. Technical capabilities that the toolbox did not have: run a transformation, run a query, call a plugin, report an error.

Both looked the same in the toolbox. Both took the whole message and a context object as input, and returned them as output. Most declared the outcomes Success and Fail. Callers took the result out of several levels before they used it.

Work that needed its own run started with Dispatch Workflow, mostly without a wait, or with Execute Workflow.

In one analysed setup of 220 definitions:

- 116 definitions were usable as activity. 144 definitions called another definition, at 373 call sites;
- the three most-called reusable definitions were technical wrappers, with 31, 23 and 21 calling definitions;
- the longest call chain was 12 definitions deep;
- 139 of the 149 declared outcomes were named Success or Fail. 485 Set Output activities in 98 definitions returned results;
- 100 dispatches, 8 Execute Workflow calls and 6 bulk dispatches were the rest of the 487 call sites;
- 86 of the dispatches went to one workflow that reported errors;
- 106 definitions had "auto-update consuming workflows" on;
- 220 of the 373 call sites had a pinned version. 4 of those pointed to a version that was not the one in the export.

## How to recognise it

Search your export for:

- Definitions marked usable as activity. For each, count its callers and read its inputs, outputs and outcomes.
- Reusable definitions with a technical name, no decision in the body and many callers. These are missing activities.
- Inputs and outputs typed Object that contain the whole request or a context object.
- Outcomes named Success and Fail. See [failure and rejection](fail-and-reject.md).
- Expressions in callers that take a result out of several levels.
- Dispatch Workflow and Execute Workflow call sites: the target, whether it waits, and whether anything reads the result.
- The call graph. Find the longest chains and the levels that have one step.
- A Finish activity or a trigger inside a reusable definition.
- The auto-update setting of each reusable definition.

Sort the reusable definitions into two lists: business sub-processes and technical wrappers. The second list is the work for the platform team.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Workflow usable as activity, a business sub-process | A reusable activity with typed inputs, outputs and business outcomes |
| Workflow usable as activity, a technical wrapper | An activity that the platform team builds. The wrapper goes away |
| The whole message and a context object in and out | The values that the sub-process uses and produces |
| Execute Workflow | Dispatch Workflow that waits for completion |
| Dispatch Workflow without waiting | Dispatch Workflow. The outcome is Dispatched |
| A body that reads a variable of its caller | An input of the reusable activity |
| Finish inside a reusable workflow | Complete with an outcome. The caller decides whether the workflow ends |
| Auto-update of consuming workflows | Callers stay on their version. An upgrade plan moves them |

## What the converter does

- The converter imports a workflow marked usable as activity as a reusable activity. It does not read the incident strategy and the activation strategy. The strategies of the calling workflow apply.
- The converter changes Complete and checks its outcome against what the definition declares. If no Complete gets to an outcome, the converter removes it from the contract (`ELS3-BEHAVIOUR-OUTCOME-UNREACHED`). If a Complete names an outcome without a declaration, the converter declares it (`ELS3-BEHAVIOUR-OUTCOME-UNDECLARED`).
- The converter changes Set Output of a declared output. It refuses a name that the definition does not declare (`ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT`).
- The converter refuses Finish in a reusable body (`ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED`). It refuses a body that starts from a trigger (`ELS3-REUSABLE-UNSUPPORTED-START-TRIGGER`).
- A converted body cannot see the inputs and variables of a caller. Before you export, give the body what it needs as an input.
- The converter changes Dispatch Workflow and Execute Workflow into Dispatch Workflow. Execute Workflow always waits and is durable (`ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE`). For Dispatch Workflow, the path from the old outcome Done now leaves from Dispatched, Completed and Faulted. For Execute Workflow, it leaves from Completed and Faulted. Cancelled and DispatchFailed stay unconnected.
- If the input map is literal, the converter refuses an input that the target does not declare (`ELS3-ACTIVITY-DISPATCH-INPUT-UNDECLARED`). If an expression builds the map, the converter gives a warning (`ELS3-BEHAVIOUR-DISPATCH-INPUT-NAMES`).
- The converter changes auto-update and gives a warning (`ELS3-BEHAVIOUR-CONSUMERS-PINNED`).
- The converter changes technical wrappers into reusable activities. The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Sort reusable definitions into business sub-processes and technical wrappers | Workflow engineer and platform team |
| Build an activity for each technical wrapper. Replace its call sites | Platform team, then workflow engineer |
| For each business sub-process: name it, make its inputs and outputs narrower, give it business outcomes | Workflow engineer, with a domain expert |
| Remove levels that add no business meaning | Workflow engineer |
| For each dispatch, decide: reusable activity or separate workflow (only for one of the four reasons on the main page). Also decide whether the caller waits | Workflow engineer |
| Before the export, remove Finish and triggers from reusable bodies | Workflow engineer |
| Agree how to upgrade callers, now that they stay on their version | Workflow engineer and platform team |

A sound order is:

1. Replace the technical wrappers, because this makes every chain shorter.
2. Change the business sub-processes, from the innermost to the outermost, together with their call sites.
