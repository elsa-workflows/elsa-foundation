---
id: hand-off-between-domains
title: Start work in another domain and learn the result
principles: [diagram-is-the-procedure, pass-data-narrowly, failure-and-rejection-differ, activity-is-a-technical-capability]
capabilities: [dispatch-workflow, event, publish-event, correlation, connector-activity]
evidence: field
---

# Start work in another domain and learn the result

## Problem

A process in one domain needs work from another. Handling a claim needs the claimant registered as a party. Changing a policy needs the party administration to change an address. The other domain has its own process, its own owner and its own pace.

The hand-off goes wrong in two ways. The caller starts the work and never hears how it ended, so a claim is reported as handled while the party registration failed. Or the caller reaches into the other domain: it builds that domain's messages, knows its addresses and calls its public interface with its own credentials.

## Practice

**Every hand-off has a contract: what is asked, what comes back, and which answers are possible. The caller always learns the answer.**

```mermaid
flowchart LR
    A[Assess claim] --> B[Register claimant as party]
    B -->|Registered| C[Settle claim]
    B -->|Rejected| D[Ask claimant for details]
```

"Register claimant as party" hands work to the party domain and waits for the answer. The claim process does not know how parties are registered. It knows what to pass, what it gets back and which answers to expect.

Choose the form by where the other domain runs and how long it takes:

| The other domain | Use | The result arrives |
|---|---|---|
| Runs on the same host and answers while the caller can wait | **Dispatch Workflow** with wait for completion | As the outputs of the dispatched workflow |
| Runs on the same host and answers later, or is started by others too | **Dispatch Workflow** without waiting, then an **Event** that the other domain publishes | As the payload of the event |
| Runs on another host or is another system | A connector activity; see [Call another system](call-a-system.md) | In the answer of the call, or later as an event or a call-back; see [Wait for an event](wait-for-an-event.md) |

Four rules follow:

1. **The contract belongs to the receiving domain.** It publishes one workflow or one operation per kind of request, with typed inputs and outputs. The caller does not build the receiver's internal messages.
2. **The answer names the business result.** "Registered" and "Rejected" are values the caller routes on. A failure of the other domain is a failure; see [Tell failure from rejection](fail-and-reject.md).
3. **The engine carries the correlation.** A dispatched workflow gets the caller's correlation id unless you give it another. Do not pass it as an input.
4. **Do not call your own host's public HTTP interface to reach another workflow.** Dispatch it. A call over HTTP leaves the engine: the two runs are not linked, the correlation id is not carried, and the caller sees a status code where it could see an outcome.

## In the workflow

**In the receiving domain:**

1. Build one workflow per kind of request. Declare its inputs and outputs with their types.
2. Return the business result as an output with named values, and the details with it: the new party number, the reason for a rejection.
3. When callers do not wait, end every path with **Publish Event**. Use one event name per kind of result, bind its correlation id to the run's correlation id, and put the result in the payload.

**In the calling domain, when the caller waits:**

1. Add **Dispatch Workflow**, pick the workflow of the other domain, pass its inputs and turn on **Wait for completion**.
2. Connect **Completed** and route on the result output with a **Switch**.
3. Connect **Faulted**, **Cancelled** and **DispatchFailed**. The other domain did not finish; unless the business has a path for that, end in a **Fault** with a code and a category.

**In the calling domain, when the answer comes later:**

1. Add **Dispatch Workflow** without waiting. It ends with **Dispatched**.
2. Add an **Event** with the event name of the result. Turn off **Start new workflows** and bind its correlation id to the run's correlation id, so that only the answer for this run resumes it. An Event without a correlation id resumes on every event of that name.
3. Decide what happens when no answer comes; see [Act when something takes too long](deadlines.md).

**For another host or system:** use the connector activity for the operation. When the result comes later, the other side reports it to an endpoint or as an event, and the process waits for it as above.

## Provided by the .NET engineer

| What | Why |
|---|---|
| A connector activity per operation of a domain that runs elsewhere, named after the request: "Register party" | So the caller passes business values and never an address, a path or a query |
| A named connection to that domain | So credentials and addresses are not in the workflow |
| Named types for the request and the result of each hand-off | So both domains publish against the same contract and a mismatch is found at publication |
| An event source for results that arrive from outside the host | So an outside result resumes the waiting run as an event |
| A published list of hand-offs per domain: request, inputs, outputs, answers, event names | So a process engineer of another domain can use them without reading the workflows |

Signs that something is missing:

- A workflow builds another domain's query or message by hand.
- A workflow selects a connection or a path with a string to reach another domain.
- A workflow calls an address of its own host.
- One generic "call other domain" step is used for every request, and the request kind is an input.

## Elsa 4 capabilities used

- **Dispatch Workflow**: typed inputs checked against the target, wait for completion, the outcomes Dispatched, Completed, Faulted, Cancelled and DispatchFailed, and the child's outputs.
- **Correlation**: the dispatched run takes the caller's correlation id when none is given; an expression reads the run's correlation id through a workflow instance parameter.
- **Event**: waits for a named event, narrowed by a correlation id; its result holds the payload.
- **Publish Event**: publishes a named event with a correlation id and a payload. The event is saved with the step and delivered after it, at least once.
- **Runs view**: runs can be filtered by correlation, which shows the caller and the work it started together.

An event with a correlation id resumes waiting runs with that id. It does not narrow which workflows an event starts.

## Signs it is going wrong

- A process ends as successful while work it started elsewhere failed.
- The result of a dispatch is stored in a variable that nothing reads.
- Two domains each hold a copy of the other's message format.
- A caller polls another domain to find out whether its request is done.
- A correlation id is passed as an input and rebuilt by a script on the other side.

## Checks

- [ ] Every hand-off has a named request with typed inputs and outputs, owned by the receiving domain.
- [ ] Every hand-off has a path for each answer, and the caller cannot end before it has the answer.
- [ ] Every Dispatch Workflow that does not wait is followed by a wait for the result, or has a stated reason why the result does not matter.
- [ ] Every Event that waits for a result has a correlation id.
- [ ] No workflow calls an address of its own host.
- [ ] No correlation id is passed as an input.
- [ ] No workflow builds the internal message of another domain.
