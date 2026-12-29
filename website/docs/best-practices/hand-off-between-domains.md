# Start work in another domain and learn the result

## Problem

A process in one domain needs work from another domain. For example, a claim needs the claimant as a registered party. A change of a policy needs the party administration to change an address. The other domain has its own process, its own owner and its own pace.

The hand-off can fail in two ways. In the first way, the caller starts the work and never learns how it ended. Then the caller reports a claim as complete while the party registration failed. In the second way, the caller goes into the other domain. It builds the messages of that domain, knows its addresses and calls its public interface with its own credentials.

## What Elsa 4 does for you

- Publication of the caller checks the inputs that **Dispatch Workflow** gives to a target picked from the list. It can wait for completion and return the outputs of the child. Its outcomes are **Dispatched**, **Completed**, **Faulted**, **Cancelled** and **DispatchFailed**. A start that fails faults the step.
- A dispatched run takes the caller's [correlation id](../glossary.md#correlation-id) when the step gives none.
- When the host cancels a parent, it also cancels the child that the parent waits for.
- The Runs view filters runs by correlation id. It shows the caller and the work that the caller started together.
- **Publish Event** saves the event with the step. The host delivers the event after the step, at least once.

Elsa does not do this for you: a caller that does not wait does not learn the result. You must draw the wait for the answer.

## Practice

**Every hand-off has a contract: the request, what comes back, and which answers are possible. The caller always learns the answer.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Assess claim] --> B[Register claimant as party]
    B -->|Registered| C[Settle claim]
    B -->|Rejected| D[Ask claimant for details]
```

"Register claimant as party" gives work to the party domain and waits for the answer. The claim process does not know how the party domain registers parties. It knows what to pass, what it receives and which answers to expect.

| The other domain | Use | The result arrives |
|---|---|---|
| Runs on the same host and answers while the caller can wait | **Dispatch Workflow** with wait for completion | As the outputs of the dispatched workflow |
| Runs on the same host and answers later, or other callers also start it | **Dispatch Workflow** without a wait, then an **Event** that the other domain sends | As the payload of the event |
| Runs on another host or is another system | A connector activity; see [Call another system](call-a-system.md) | In the answer of the call, or later as an event or a call-back; see [Wait for something outside the workflow](wait-for-an-event.md) |

## Why

- **A caller that does not learn the answer reports a result that it does not have.** In the example, the caller reports the claim as complete while the registration failed.
- **The receiving domain owns its process.** If the caller builds the internal messages of the receiver, each change inside the receiver breaks the caller.
- **The host links the runs.** A dispatch carries the correlation id, so a filter on the correlation id shows the caller and the child together. A call over HTTP to your own host goes around the dispatch. The host then does not link the two runs and does not carry the correlation id. The caller sees a status code where it could see an outcome.
- **A hand-off is a contract.** The request, the result and the event names are what the other domain promised. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Rules

1. **The contract belongs to the receiving domain.** That domain publishes one workflow or one operation per kind of request, with typed inputs and outputs. The caller does not build the internal messages of the receiver.
2. **The answer names the business result.** "Registered" and "Rejected" are values that the caller routes on. A failure of the other domain is a failure; see [Tell failure from rejection](fail-and-reject.md).
3. **The host carries the correlation.** A dispatched workflow gets the caller's correlation id, unless you give it another one. Do not pass it as an input.
4. **Do not call the public HTTP interface of your own host to reach another workflow.** Dispatch it.
5. **The caller learns the answer before it reports its own result.** If a dispatch does not wait, a wait for the result follows it.

## In the workflow

**In the receiving domain:**

1. Build one workflow per kind of request. Declare its inputs and outputs with their types.
2. Return the business result as an output with named values. Return the details with it, such as the new party number and the reason for a rejection.
3. If callers do not wait, end every path with **Publish Event**. Use one event name per kind of result. Bind its correlation id to the correlation id of the run. Put the result in the payload.

**In the calling domain, when the caller waits:**

1. Add **Dispatch Workflow**. Pick the workflow of the other domain. Pass its inputs. Enable **Wait For Completion**.
2. Connect **Completed**. Route on the result output with a **Switch**.
3. Connect **Faulted** and **Cancelled**. These outcomes mean that the other domain did not finish. If the business has no path for that, end in a **Fault** with a code and a category.

**In the calling domain, when the answer comes later:**

1. Let two paths leave the step before the request, so that the wait exists before the answer can come. See "Keeping the answer from being missed" in [Wait for something outside the workflow](wait-for-an-event.md). On one path, add **Dispatch Workflow** without a wait. It ends with **Dispatched**.
2. On the other path, add an **Event** with the event name of the result. Disable **Start new workflows**. Bind its correlation id to the correlation id of the run. Then an event of that name resumes it only if the event has this correlation id or no correlation id. An Event without a correlation id resumes only on an event of that name that has no correlation id. A correlation id limits which waiting runs resume. It does not limit which workflows start. A workflow that starts on the event gets the correlation id of the event.
3. Decide what happens when no answer comes; see [Act when something takes too long](deadlines.md).

**For another host or system:** use the connector activity for the operation. If the result comes later, the other side reports it to an endpoint or as an event. The process waits for it as above.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A connector activity per operation of a domain that runs elsewhere, named after the request: "Register party" | Connector activity | A workflow builds a query or message of another domain by hand. Or one generic "call other domain" step takes the kind of request as an input |
| A named connection to that domain | Connection | A workflow selects a connection or a path with a string to reach another domain |
| Named types for the request and the result of each hand-off | Activity | Two domains each hold a copy of the message format of the other domain |
| An event source for results that arrive from outside the host | Trigger | A caller polls another domain to know whether its request is complete |
| A published list of the hand-offs of each domain: request, inputs, outputs, answers, event names | Agreement | A workflow engineer of another domain must open the workflows to know how to use them |

## Elsa 4 capabilities used

- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: publication of the caller checks the typed inputs that the step gives to a target picked from the list. Its outcomes are Dispatched, Completed, Faulted, Cancelled and DispatchFailed. A start that fails faults the step. A child that the step waits for gives its outputs to the step and stops when the host cancels its parent.
- **[Dispatch Workflow correlation](../reference/activities/runtime/dispatch-workflow.md)**: the dispatched run takes the caller's correlation id when the step gives none. An expression reads the correlation id of the run.
- **[Event](../reference/activities/primitives/event.md)**: waits for a named event. Its result holds the payload.
- **[Event correlation id](../reference/activities/primitives/event.md)**: the wait resumes only on an event with the same correlation id, or on one with no correlation id.
- **[Publish Event](../reference/activities/primitives/publish-event.md)**: sends a named event with a payload. The host saves the event with the step and delivers it after the step, at least once.
- **[Publish Event correlation id](../reference/activities/primitives/publish-event.md)**: gives the sent event the correlation id of the run that waits for it.
- **Runs view**: filters runs by correlation id.

## Checks

- [ ] Every hand-off has a named request with typed inputs and outputs. The receiving domain owns it.
- [ ] Every hand-off has a path for each answer.
- [ ] No path of the caller reports its result before the answer of the hand-off arrives.
- [ ] Every Dispatch Workflow that does not wait has a later wait for the result, or a description that says why the result does not matter.
- [ ] A later step reads every captured result of a Dispatch Workflow.
- [ ] Every Event that waits for a result has a correlation id.
- [ ] No workflow calls an address of its own host.
- [ ] No step passes a correlation id as an input.
- [ ] No workflow builds the internal message of another domain.
