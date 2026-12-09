---
id: migrate-notify-the-caller
title: "Migrating from Elsa 3: reporting the result"
practice: notify-the-caller
---

# Migrating from Elsa 3: reporting the result

The Elsa 4 practice is on [Report the result to whoever started the process](../notify-the-caller.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

An Elsa 3 intake endpoint that could not answer in time wrote "accepted" and dispatched the process without waiting. The result then went back in a separate "inform" step, built from workflows:

1. A generic inform workflow, used as an activity. It looks up the caller's settings by id, validates the outgoing message, transforms it, fetches a token, posts it and transforms the response.
2. Small wrapper workflows around it that decide who is told: the requesting party always, the front office also on errors, batch items only on error and only when a flag is set.
3. The inform step placed at the end of the orchestrating workflow, after a join of the success path and the modelled failure paths.

A Fault anywhere before the inform step ended the run without it. A dispatched process that faulted was seen by nobody, because the dispatcher did not wait. A failed call-back had no record and no second attempt in the diagram.

In one analysed setup of 220 definitions:

- about 8 definitions dealt with informing a caller;
- three intake endpoints answered 202 and dispatched their process without waiting;
- in one orchestrating workflow the modelled failure paths reached the inform step, and its Fault activities and every fault inside a sub-workflow went past it;
- in a second, three Fault activities went past the inform step;
- in the third, the inform step was the last step of the successful path only, so a failed transaction informed nobody;
- in one process a hand-off to another domain ran after the inform step, so its result could not be in the message;
- one reusable definition declared the outcomes Informed and Not_Informed; a failed call-back had no record and no path in the parts that were read.

## How to recognise it

Search your export for:

- Endpoints that write a 202 response after a Dispatch Workflow.
- Definitions named after informing, notifying or calling back, and their callers.
- The position of the inform step in each orchestrating workflow. List every path that ends without passing it: each Fault activity, each End, each unconnected outcome.
- Steps that run after the inform step.
- Decisions around the inform step that read a flag or the kind of caller.
- The outcomes of the inform definition, and whether its callers connect the failing one.
- HTTP calls inside the inform definition, and what follows their failure outcomes.

Per process, write down: who is told, on which endings, by which step, and what happens when the message does not arrive.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Intake that answers "accepted" and dispatches without waiting | An outer workflow that accepts, dispatches the process with wait for completion, and reports |
| Inform step at the end of the successful path | One report step that every outcome of the dispatched process leads to |
| A fault that skips the inform step | The outcome Faulted of Dispatch Workflow, connected to the report step |
| Generic inform workflow with lookup, transformation, token and post | A call-back activity with a named connection |
| Wrapper workflows that decide who is told | One report step; the recipients come from data |
| Call-back without a record | A delivery record per attempt, and an outcome for "Not delivered" |
| Inform between workflows on the same host over HTTP | Publish Event, and an Event in the waiting workflow |

## What the converter does

- Dispatch Workflow converts. A dispatch that did not wait still does not wait: the converter does not change it. Its old Done connection maps to Dispatched, Completed and Faulted.
- Send HTTP Request converts. A non-flow Send HTTP Request with a Done connection in a flowchart gets a warning, because Elsa 4 selects Done for a 2xx status and Failed otherwise (`ELS3-BEHAVIOUR-HTTP-OUTCOME-SINGLE`).
- A literal Authorization value is not carried over (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`).
- Publish Event converts with its event name, correlation id, local-event setting and a JSON payload.
- The inform workflow and its wrappers convert as reusable activities. A declared outcome that no Complete reaches is dropped (`ELS3-BEHAVIOUR-OUTCOME-UNREACHED`).
- The position of the inform step does not change. Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Per process: list who is told, on which endings, and what happens when the message does not arrive | Process engineer, with the owner of the process |
| Agree with each caller: the reference, the result messages, and what a repeat looks like | Process engineer and .NET engineer, with the caller |
| Build the call-back activity with connections, outcomes and a delivery record | .NET engineer |
| Split each asynchronous process into an outer workflow that reports and the process itself | Process engineer |
| Move steps that can change the result to before the report | Process engineer |
| Decide the path for "Not delivered" | Process engineer, with operations |
| Replace the wrapper workflows by one report step and recipient data | Process engineer |

A sound order is: first make every ending reach the report, because that closes the gap callers notice, then replace the generic inform workflow by the call-back activity.
