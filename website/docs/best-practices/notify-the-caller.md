---
id: notify-the-caller
title: Report the result to whoever started the process
principles: [diagram-is-the-procedure, failure-and-rejection-differ, activity-is-a-technical-capability]
capabilities: [dispatch-workflow, publish-event, event, connector-activity, compensation-scope, incidents, run-history]
evidence: field
---

# Report the result to whoever started the process

## Problem

Someone starts a process and wants to know how it ended. An intermediary submits an application and must hear whether the policy was issued. A front office starts a policy change and must show the customer the result.

When the process takes longer than the caller can wait, the caller gets "accepted" and the result has to follow. That second message is easy to lose. It is drawn at the end of the successful path, so a rejection or a failure ends the process before it. Or it is sent, the other side does not answer, and nothing records that the caller was never told.

## Practice

**Reporting the result is a step of the process. Every ending reaches it, a rejection and a failure included, and it has outcomes of its own.**

```mermaid
flowchart LR
    A[Accept application] --> B[Handle application]
    B -->|Policy issued| R[Report result to intermediary]
    B -->|Rejected| R
    B -->|Could not be handled| R
    R -->|Delivered| E[Close]
    R -->|Not delivered| F[Hand over to operations]
```

Choose the form by whether the caller waits:

| The caller | Use | The result |
|---|---|---|
| Waits for the answer | The response of the endpoint; see [Offer a process over HTTP](expose-http-api.md) | Is in the response, a rejection included |
| Does not wait and is another system | An acceptance with a reference now, and a call-back later through a connector activity; see [Call another system](call-a-system.md) | Is a message to the caller that carries the reference |
| Does not wait and is a workflow on the same host | **Publish Event** | Is the payload of an event that the caller waits for; see [Start work in another domain](hand-off-between-domains.md) |

Five rules follow:

1. **The acceptance gives the caller a reference.** Use the correlation id of the run. The result message carries the same reference.
2. **One report step, and every business ending leads to it.** "Issued" and "Rejected" are both results the caller must hear.
3. **A failure is reported too.** Put the work where a failure comes back as an outcome, so that the report step still runs. See the steps below.
4. **A report that does not arrive has a path.** "Not delivered" is an outcome of the report step, and someone owns it.
5. **Report after the last step that can change the result.** No step that can still fail or reject comes after the report.

## In the workflow

1. Decide per caller whether it waits. A caller that waits gets the result in the response and this page ends here.
2. Split the process in two workflows. The outer one accepts, starts the work and reports. The inner one is the process itself.
3. In the outer workflow, start the inner one with **Dispatch Workflow** and **Wait for completion**.
   - **Completed**: read the business result from the outputs and report it, whether it is "issued" or "rejected".
   - **Faulted**, **Cancelled** and **DispatchFailed**: report "could not be handled" with the reference. The incident of the inner run stays open for operations.
4. Inside the inner workflow, a group of writes in a **Compensation Scope** ends with **Compensated** when a write fails. That is an outcome, so the process continues to a result. See [Undo partial work](undo-partial-work.md).
5. Report with one step:
   - To another system: the call-back activity for that caller. Pass the reference and the result.
   - To workflows on the same host: **Publish Event** with one event name per kind of result, the run's correlation id as its correlation id, and the result as payload.
6. Connect the outcomes of the call-back activity. For "Not delivered", decide with the business what happens: a later attempt, a task for a person, or both. See [People in the process](people-in-the-process.md).
7. Where the recipient differs per party, take it from data and keep one report step. See [Vary behaviour per product or party](vary-per-product.md).

A fault in the outer workflow itself still stops that run before the report, under the incident strategy described on [Tell failure from rejection](fail-and-reject.md). Keep the outer workflow small so that little can fail there, and agree who informs the caller when it does: operations own that case.

## Provided by the .NET engineer

A **call-back activity** per kind of caller.

| Aspect | What to provide |
|---|---|
| Name | The business act: "Report result to intermediary" |
| Inputs | The recipient as an identifier, the reference, the result. No address and no credentials |
| Connection | A named connection per recipient or per kind of recipient |
| Outcomes | "Delivered" and "Not delivered", and "Refused" when the recipient can refuse a report |
| Short failures | Repeated attempts inside the activity before it ends with "Not delivered" |
| Repeats | The operation key the engine gives the activity is sent with the report, so the recipient can drop a second copy |
| Delivery record | One record per attempt: recipient, reference, time and the recipient's answer, kept where operations and the business can read it |

"Not delivered" is an outcome here, and not a fault, because the process has a business path for it and because a fault at this point would stop a run whose result is already final.

Signs that something is missing:

- The report is built in the workflow from a mapping, a token step and an HTTP call.
- A script selects the recipient's address or message format.
- Nobody can say whether a given caller was told a given result.

## Elsa 4 capabilities used

- **Dispatch Workflow** with wait for completion: a failure of the inner run comes back as the outcome Faulted.
- **Compensation Scope**: a failed group of writes comes back as the outcome Compensated.
- **Publish Event**: a named event with a correlation id and a payload. It is saved with the step and delivered after it, at least once, to waiting runs and to workflows that start on the event.
- **Standalone event triggers**: start a workflow on an event without changing its diagram, with delivery details per trigger.
- **Connector SDK**: the base for the call-back activity.
- **Run history and incidents**: what the report step did, and where a stopped run is found by its correlation id.

Publish Event has one outcome, Done. It tells that the event was published, not that anyone acted on it. A receiver can get the same event twice; see [Survive a repeated request](repeat-safely.md).

## Signs it is going wrong

- The report is the last step of the successful path only.
- A caller is told "accepted" and then hears nothing when the process fails.
- A step that can change the result runs after the report.
- Several small workflows each decide who is told.
- A failed call-back leaves no trace and has no path.
- Callers poll for a result because they do not trust the report.

## Checks

- [ ] Every process that answers "accepted" has a report step.
- [ ] Every business ending of the process leads to the report step.
- [ ] The Faulted, Cancelled and DispatchFailed outcomes of the dispatched process lead to the report step.
- [ ] No step that can fail or reject comes after the report step.
- [ ] Every outcome of the report step is connected, and "Not delivered" has an owner.
- [ ] The acceptance and the result carry the same reference.
- [ ] Every call-back leaves a delivery record.
