# Report the result to whoever started the process

## Problem

Someone starts a process and wants to know how it ended. For example, an intermediary submits an application and must hear if the insurer issued the policy. A front office starts a policy change and must show the customer the result.

If the process takes longer than the caller can wait, the caller gets "accepted", and the result must follow later. That second message is easy to lose. The workflow engineer draws it at the end of the successful path, so a rejection or a failure ends the process before it. Or the workflow sends it and the other side does not answer. Then nothing records that the caller never heard the result.

## What Elsa 4 does for you

- A caller that waits gets the answer in the HTTP response. If the workflow faults before it answers, the endpoint answers 500. See [Offer a process over HTTP](expose-http-api.md).
- **Dispatch Workflow** with **Wait For Completion** gives, as an outcome, how the started run ended: Completed, Faulted or Cancelled. A start that fails faults the step.
- Every run keeps its history and its [incidents](../glossary.md#incident). You can find a stopped run by its [correlation id](../glossary.md#correlation-id).
- **Publish Event** saves the event with the step. After the step, the host delivers the event at least once to waiting runs. An event without a correlation id also goes to workflows that start on the event. A local event reaches only the waits of its own run and starts no workflow.

What Elsa does not do for you: it tells nothing to a caller that does not wait. The host does not send a result to anyone. It does not record if a caller got the result.

## Practice

**Make the report of the result a step of the process. Every end reaches it, a rejection and a failure included. The report step has outcomes of its own.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Accept application] --> B[Handle application]
    B -->|Policy issued| R[Report result to intermediary]
    B -->|Rejected| R
    B -->|Could not be handled| R
    R -->|Delivered| E[Close]
    R -->|Not delivered| F[Hand over to operations]
```

The path "Could not be handled" is the one place where the diagram shows a failure. The business must act on it: the caller must hear that the process could not complete the request. The path has a business name. The workflow engineer draws it once, at the boundary of the process, not after each step. See principle 3 in the [principles](principles.md).

| The caller | Use | The result |
|---|---|---|
| Waits for the answer | The response of the endpoint; see [Offer a process over HTTP](expose-http-api.md) | Is in the response, a rejection included |
| Does not wait and is another system | An acceptance with a reference now, and a call-back later through a connector activity; see [Call another system](call-a-system.md) | Is a message to the caller that carries the reference |
| Does not wait and is a workflow on the same host | **Publish Event** | Is the payload of an event that the caller waits for; see [Start work in another domain and learn the result](hand-off-between-domains.md) |

## Why

- **Every other end skips a report at the end of the successful path.** Then a rejection or a failure leaves a caller that heard "accepted" and nothing after it.
- **The caller cannot see inside the process.** Without a report, the caller polls, or a person phones.
- **A report that does not arrive is a business problem.** The process has a final result that the caller does not know. Someone must act on that.
- **A report sent too early can be wrong.** A step after the report can still change the result.

## Rules

1. **The acceptance gives the caller a reference.** Use the correlation id of the run. The result message carries the same reference.
2. **One report step, and every business end leads to it.** "Issued" and "Rejected" are both results the caller must hear.
3. **Report a failure too, from one place.** Put the work in a place where a failure comes back as an outcome. Then the report step still runs. At the boundary of the process, give the failure a business name, such as "Could not be handled". See [Tell failure from rejection](fail-and-reject.md).
4. **A report that does not arrive has a path.** "Not delivered" is an outcome of the report step, and someone owns it.
5. **Report after the last step that can change the result.** No step that can still fail or reject comes after the report.

## In the workflow

1. Decide per caller if it waits. A caller that waits gets the result in the response. For that caller, this page ends here.
2. Split the process in two workflows. The outer one accepts, starts the work and reports. The inner one is the process itself.
3. In the outer workflow, start the inner one with **Dispatch Workflow**. Set **Wait For Completion**. Select the inner workflow from the list. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
   - **Completed**: read the business result from the outputs. Report it. The result can be "issued" or "rejected".
   - **Faulted** and **Cancelled**: report "could not be handled" with the reference. The incident of the inner run stays open for the operator.
4. Inside the inner workflow, if a write fails, a group of writes in a **Compensation Scope** ends with **Compensated**. That is an outcome, so the process continues to a result. See [Undo partial work](undo-partial-work.md).
5. Report with one step:
   - To another system: the call-back activity for that caller. Pass the reference and the result.
   - To workflows on the same host: use **Publish Event** with one event name per kind of result. Give it the correlation id of the run as its correlation id. Give it the result as payload.
6. Connect the outcomes of the call-back activity. For "Not delivered", decide with the business what happens: a later attempt, a task for a person, or both. See [Hand a case to a person and continue](people-in-the-process.md).
7. If the recipient is different per party, read the recipient from data. Keep one report step. See [Vary behaviour per product or party](vary-per-product.md).

A fault in the outer workflow itself still stops that run before the report. The incident strategy of [Tell failure from rejection](fail-and-reject.md) applies. Keep the outer workflow small so that little can fail there. In that case, the operator informs the caller.

Publish Event has one outcome, Done. It tells that the step sent the event, not that anyone acted on it. A receiver can get the same event twice. See [Survive a repeated request](repeat-safely.md).

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A call-back activity per kind of caller, named after the business act, such as "Report result to intermediary". Outcomes: "Delivered", "Not delivered", and "Refused" if the recipient can refuse a report | Connector activity | The workflow builds the report from a mapping, a token step and an HTTP call |
| A named connection per recipient or per kind of recipient | Connection | A script selects the address or message format of the recipient |
| Repeated attempts for short failures inside the call-back activity, before it ends with "Not delivered" | Connector activity | A single failed call ends the report, or the workflow engineer draws the retries in the workflow |
| The [operation key](../glossary.md#operation-key) sent with the report, so the recipient can drop a second copy | Connector activity | A recipient gets the same result twice and acts on it twice |
| A delivery record per attempt: recipient, reference, time and the answer of the recipient | Report | Nobody can say if a given caller got a given result |
| The reference, the result messages and what a repeat looks like, agreed with each caller | Agreement | A caller cannot match a result to its request |

When you ask for a call-back activity, give the recipient as an identifier, the reference and the result as inputs. Give no address and no credentials. "Not delivered" is an outcome, not a fault. The process has a business path for it. And a fault at this point stops a run whose result is already final. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** with wait for completion: a failure of the inner run comes back as the outcome Faulted.
- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: a failed group of writes comes back as the outcome Compensated. *Not yet run by the default host.*
- **[Publish Event](../reference/activities/primitives/publish-event.md)**: a named event with a payload, which the host saves with the step. After the step, the host delivers it at least once to waiting runs. An event without a correlation id also goes to workflows that start on the event. A local event reaches only the waits of its own run and starts no workflow.
- **[Publish Event correlation id](../reference/activities/primitives/publish-event.md)**: the event carries the correlation id of the run, so that the waiting run receives it.
- **Standalone event triggers**: start a workflow on an event without a change to its diagram. Each trigger shows its delivery details.
- **Connector activities with a connection input**: the base for the call-back activity.
- **Run history and incidents**: the run history shows whether the report step ran, and when. You find a stopped run by its correlation id.

## Checks

- [ ] Every process that answers "accepted" has a report step.
- [ ] Every business end of the process leads to the report step.
- [ ] The Faulted outcome of the dispatched process leads to the report step.
- [ ] The Cancelled outcome of the dispatched process leads to the report step.
- [ ] No path for a failure comes after a single step.
- [ ] The diagram shows "Could not be handled" once, in the outer workflow.
- [ ] No step that can fail or reject comes after the report step.
- [ ] Every outcome of the report step is connected.
- [ ] The "Not delivered" path ends at a user task or at a later attempt.
- [ ] The acceptance and the result carry the same reference.
- [ ] Every call-back leaves a delivery record.
- [ ] No script selects the address or message format of a recipient.
