# Migrating from Elsa 3: reporting the result

The Elsa 4 practice is on [Report the result to whoever started the process](../notify-the-caller.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Sometimes an Elsa 3 intake endpoint could not answer in time. Then it wrote "accepted" and dispatched the workflow without a wait. A separate "inform" step then sent the result back. Workflows made that step:

1. A generic inform workflow, used as an activity. It reads the settings of the caller by id and validates the outgoing message. Then it transforms the message, gets a token, posts the message and transforms the response.
2. Small wrapper workflows around it that decide who gets the message. The requesting party always gets it. The front office also gets it on a failure. Batch items get it only on a failure, and only when a flag is on.
3. The inform step at the end of the orchestrating workflow, after a join of the success path and the modelled failure paths.

A Fault anywhere before the inform step ended the run without that step. Nobody saw a dispatched workflow that faulted, because the dispatcher did not wait. A failed call-back had no record and no second attempt in the diagram.

In one analysed setup of 220 definitions:

- about 8 definitions informed a caller;
- three intake endpoints answered 202 and dispatched their workflow without a wait;
- in one orchestrating workflow, the modelled failure paths reached the inform step. Its Fault activities and each fault in a sub-workflow went past that step;
- in a second workflow, three Fault activities went past the inform step;
- in the third workflow, the inform step was the last step of the successful path only. So a failed transaction informed nobody;
- in one workflow, a hand-off to another domain ran after the inform step. So the message could not contain the result of that hand-off;
- one reusable definition declared the outcomes Informed and Not_Informed. In the parts that we read, a failed call-back had no record and no path.

## How to recognise it

Search your export for:

- Endpoints that write a 202 response after a Dispatch Workflow.
- Definitions with a name about informing, notifying or calling back, and their callers.
- The position of the inform step in each orchestrating workflow. List each path that ends without the inform step: each Fault activity, each End, each outcome without a connection.
- Steps that run after the inform step.
- Decisions around the inform step that read a flag or the kind of caller.
- The outcomes of the inform definition, and if its callers connect the outcome for a failure.
- HTTP calls in the inform definition, and the steps after their failure outcomes.

For each workflow, write down: who gets the message, on which endings, from which step, and what happens when the message does not arrive.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Intake that answers "accepted" and dispatches without a wait | An outer workflow that accepts, dispatches the workflow with a wait for completion, and reports |
| Inform step at the end of the successful path | One report step that each outcome of the dispatched workflow leads to |
| A fault that skips the inform step | The outcome Faulted of Dispatch Workflow, connected to the report step |
| Generic inform workflow with lookup, transformation, token and post | A call-back activity with a named connection |
| Wrapper workflows that decide who gets the message | One report step; the recipients come from data |
| Call-back without a record | A delivery record for each attempt, and an outcome for "Not delivered" |
| Inform over HTTP between workflows on the same host | Publish Event, and an Event in the waiting workflow |

## What the converter does

- Dispatch Workflow converts. The converter does not change a dispatch that did not wait, so it still does not wait. The path from its old outcome Done now leaves from Dispatched, Completed and Faulted.
- Send HTTP Request converts. The converter gives a warning for a non-flow Send HTTP Request in a flowchart with a path from Done (`ELS3-BEHAVIOUR-HTTP-OUTCOME-SINGLE`). The reason: Elsa 4 selects Done for a 2xx status and Failed for all other status codes.
- The converter does not copy a literal Authorization value (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`).
- Publish Event converts with its event name, correlation id, local-event setting and a JSON payload.
- The inform workflow and its wrappers convert as reusable activities. The converter removes a declared outcome that no Complete reaches (`ELS3-BEHAVIOUR-OUTCOME-UNREACHED`).
- The position of the inform step does not change. The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| For each workflow: list who gets the message, on which endings, and what happens when the message does not arrive | Workflow engineer, with the owner of the business process |
| Agree with each caller: the reference, the result messages, and the form of a repeat | Workflow engineer and the platform team, with the caller |
| Make the call-back activity with connections, outcomes and a delivery record | Platform team |
| Split each asynchronous workflow into an outer workflow that reports, and the workflow that does the work | Workflow engineer |
| Move steps that can change the result to a position before the report | Workflow engineer |
| Decide the path for "Not delivered" | Workflow engineer, with the operator |
| Replace the wrapper workflows with one report step and recipient data | Workflow engineer |

A sound order is:

1. Make each ending reach the report. That closes the gap that callers see.
2. Replace the generic inform workflow with the call-back activity.
