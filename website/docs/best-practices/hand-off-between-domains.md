# Start work in another domain and learn the result

## Problem

A process in one domain needs work from another. Handling a claim needs the claimant registered as a party. Changing a policy needs the party administration to change an address. The other domain has its own process, its own owner and its own pace.

The hand-off goes wrong in two ways. The caller starts the work and never hears how it ended, so a claim is reported as handled while the party registration failed. Or the caller reaches into the other domain: it builds that domain's messages, knows its addresses and calls its public interface with its own credentials.

## What you get without doing anything

- **Dispatch Workflow** checks the inputs against the target workflow, can wait for completion, and returns the child's outputs. Its outcomes are **Dispatched**, **Completed**, **Faulted**, **Cancelled** and **DispatchFailed**.
- A dispatched run takes the caller's [correlation id](../glossary.md#correlation-id) when the step gives none.
- A child that a workflow waits for is cancelled when its parent is cancelled.
- The Runs view filters runs by correlation id, which shows the caller and the work it started together.
- **Publish Event** saves the event with the step and delivers it after the step, at least once.

Not done for you: a caller that does not wait does not learn the result. The wait for the answer must be drawn.

## Practice

**Every hand-off has a contract: what is asked, what comes back, and which answers are possible. The caller always learns the answer.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Assess claim] --> B[Register claimant as party]
    B -->|Registered| C[Settle claim]
    B -->|Rejected| D[Ask claimant for details]
```

"Register claimant as party" hands work to the party domain and waits for the answer. The claim process does not know how parties are registered. It knows what to pass, what it gets back and which answers to expect.

| The other domain | Use | The result arrives |
|---|---|---|
| Runs on the same host and answers while the caller can wait | **Dispatch Workflow** with wait for completion | As the outputs of the dispatched workflow |
| Runs on the same host and answers later, or is started by others too | **Dispatch Workflow** without waiting, then an **Event** that the other domain publishes | As the payload of the event |
| Runs on another host or is another system | A connector activity; see [Call another system](call-a-system.md) | In the answer of the call, or later as an event or a call-back; see [Wait for something outside the workflow](wait-for-an-event.md) |

## Why

- **A caller that does not learn the answer reports a result it does not have.** In the example, the claim is reported as handled while the registration failed.
- **The receiving domain owns its process.** When the caller builds the receiver's internal messages, every change inside the receiver breaks the caller.
- **The engine links the runs.** A dispatch carries the correlation id and shows the caller and the child together. A call over HTTP to the own host leaves the engine: the two runs are not linked, the correlation id is not carried, and the caller sees a status code where it could see an outcome.
- **A hand-off is a contract.** The request, the result and the event names are what the other domain promised. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Rules

1. **The contract belongs to the receiving domain.** It publishes one workflow or one operation per kind of request, with typed inputs and outputs. The caller does not build the receiver's internal messages.
2. **The answer names the business result.** "Registered" and "Rejected" are values the caller routes on. A failure of the other domain is a failure; see [Tell failure from rejection](fail-and-reject.md).
3. **The engine carries the correlation.** A dispatched workflow gets the caller's correlation id unless you give it another. Do not pass it as an input.
4. **Do not call your own host's public HTTP interface to reach another workflow.** Dispatch it.
5. **The caller learns the answer before it reports its own result.** A dispatch that does not wait is followed by a wait for the result.

## In the workflow

**In the receiving domain:**

1. Build one workflow per kind of request. Declare its inputs and outputs with their types.
2. Return the business result as an output with named values, and the details with it: the new party number, the reason for a rejection.
3. When callers do not wait, end every path with **Publish Event**. Use one event name per kind of result, bind its correlation id to the run's correlation id, and put the result in the payload.

**In the calling domain, when the caller waits:**

1. Add **Dispatch Workflow**, pick the workflow of the other domain, pass its inputs and turn on **Wait for completion**.
2. Connect **Completed** and route on the result output with a **Switch**.
3. Connect **Faulted**, **Cancelled** and **DispatchFailed**. The other domain did not finish. Unless the business has a path for that, end in a **Fault** with a code and a category.

**In the calling domain, when the answer comes later:**

1. Add **Dispatch Workflow** without waiting. It ends with **Dispatched**.
2. Add an **Event** with the event name of the result. Turn off **Start new workflows** and bind its correlation id to the run's correlation id, so that only the answer for this run resumes it. An Event without a correlation id resumes on every event of that name. A correlation id narrows which waiting runs resume; it does not narrow which workflows an event starts.
3. Decide what happens when no answer comes; see [Act when something takes too long](deadlines.md).

**For another host or system:** use the connector activity for the operation. When the result comes later, the other side reports it to an endpoint or as an event, and the process waits for it as above.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A connector activity per operation of a domain that runs elsewhere, named after the request: "Register party" | Connector activity | A workflow builds another domain's query or message by hand, or one generic "call other domain" step is used for every request with the request kind as an input |
| A named connection to that domain | Connection | A workflow selects a connection or a path with a string to reach another domain |
| Named types for the request and the result of each hand-off | Activity | Two domains each hold a copy of the other's message format |
| An event source for results that arrive from outside the host | Trigger | A caller polls another domain to find out whether its request is done |
| A published list of hand-offs per domain: request, inputs, outputs, answers, event names | Agreement | A workflow engineer of another domain must open the workflows to find out how to use them |

## Elsa 4 capabilities used

- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: typed inputs checked against the target, wait for completion, the outcomes Dispatched, Completed, Faulted, Cancelled and DispatchFailed, and the child's outputs. A child that the caller waits for is cancelled with its parent.
- **[Dispatch Workflow correlation](../reference/activities/runtime/dispatch-workflow.md)**: the dispatched run takes the caller's correlation id when none is given; an expression reads the run's correlation id.
- **[Event](../reference/activities/primitives/event.md)**: waits for a named event; its result holds the payload.
- **[Event correlation id](../reference/activities/primitives/event.md)**: narrows which waiting runs a named event resumes.
- **[Publish Event](../reference/activities/primitives/publish-event.md)**: publishes a named event with a payload. The event is saved with the step and delivered after it, at least once.
- **[Publish Event correlation id](../reference/activities/primitives/publish-event.md)**: gives the published event the correlation id of the run that waits for it.
- **Runs view**: runs can be filtered by correlation id.

## Checks

- [ ] Every hand-off has a named request with typed inputs and outputs, owned by the receiving domain.
- [ ] Every hand-off has a path for each answer.
- [ ] No path of the caller reports its result before the answer of the hand-off has arrived.
- [ ] Every Dispatch Workflow that does not wait is followed by a wait for the result, or the step's description says why the result does not matter.
- [ ] Every captured result of a Dispatch Workflow is read by a later step.
- [ ] Every Event that waits for a result has a correlation id.
- [ ] No workflow calls an address of its own host.
- [ ] No correlation id is passed as an input.
- [ ] No workflow builds the internal message of another domain.
