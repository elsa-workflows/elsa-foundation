---
id: wait-for-an-event
title: Wait for something outside the workflow
principles: [diagram-is-the-procedure, activity-is-a-technical-capability]
capabilities: [event, publish-event, http-endpoint-wait, standalone-triggers, delay]
evidence: none
---

# Wait for something outside the workflow

## Problem

A process reaches a point where it can do nothing until something happens elsewhere. The policyholder pays the first premium. The bank confirms a direct debit mandate. Another department finishes its assessment. This can take a minute or three weeks.

The process must stop there and continue at the right moment, in the right run. If it asks "has it happened yet?" every few minutes, the diagram fills with a loop that is not part of the procedure, and thousands of runs do work while nothing happens. If the answer reaches the wrong run, one customer's payment activates another customer's policy.

## Practice

**Draw the wait as one step that names what the process waits for, and put the business key in that name.**

```mermaid
flowchart LR
    A[Send payment request] --> B[Wait: first premium paid for this policy]
    B --> C[Activate policy]
```

The wait is one box. The run is stored when it reaches the box and continues when the event arrives. Nothing runs in between.

Five rules follow:

1. **A wait is a step, not a loop.** A waiting run does no work: its state is stored and it continues when a message for it arrives. A loop with a delay and a check does work in every run, on every pass.
2. **The run waits for its own event.** An event is matched on its name, so the name carries the business key: "first premium paid for policy P-1042", not "premium paid". With the bare name, one event resumes every run that waits for it.
3. **The wait is in place before the answer can come.** An event that is published before the wait exists is not kept for it. Order the steps so that this cannot happen, and make a missed answer recoverable.
4. **Every wait has a deadline.** A wait without one is a run that can stay open for ever. See [Deadlines](deadlines.md).
5. **A signal from outside the host comes in through a door that the host owns**: an HTTP call-back or a trigger. The workflow does not reach out to look for it.

## In the workflow

**Waiting for an event from another workflow:**

1. Add **Event** where the process must wait.
2. Compute the event name from a fixed part and the business key, for example the text "first-premium-paid/" followed by the policy number.
3. Turn **Start new workflows** off. It is on when you add the activity, and an Event that may start a workflow is a start point, not a wait.
4. Take what you need from the event's payload where you need it. Do not copy the whole payload into variables; see [Payloads](payloads.md).
5. In the workflow that reports the event, add **Publish Event** with the same name, built the same way, and a small payload: identifiers and the result, not documents.
6. Give the wait a deadline. See [Deadlines](deadlines.md).

**Waiting for a call-back from another system:**

1. Add **HTTP Endpoint** in the middle of the workflow, with **Start new workflows** off.
2. Give it a path with the business key as a parameter, for example `mandates/{mandateId}/confirmed`, and fill **Route values** with the key of this run. Only a request for these values resumes this run. A request that no run waits for is answered with 404.
3. Pass the address to the other system in the request that asks for the work.
4. Give the wait a deadline.

**Keeping the answer from being missed:**

1. Do not put the wait after the request on one line when the other party can answer at once. Let two paths leave the step before the request: one sends the request, the other waits.
2. On the "too late" path, ask the other system for the state once before you treat the answer as missing. An answer that was missed is found there.

**Starting a workflow on an event** is a different thing from waiting in one. Leave **Start new workflows** on, or attach the workflow to a standalone Event trigger. Both listen to a fixed name and start a new run for every event; the business key then travels in the payload.

## Provided by the .NET engineer

| What | Why |
|---|---|
| A published list of event names: the fixed part, the key that follows it, and the payload | So the publisher and the waiting workflow build the same name without reading each other's diagram |
| An adapter for every outside signal that is not an HTTP call: a queue message, a file that arrives, a change in a database | So the signal reaches the host as a call-back on a waiting HTTP Endpoint, or as a delivery to a trigger. The workflow never polls |
| An application-owned event producer for a standalone Event trigger, with its own authorisation | So an event that starts work comes from a trusted source and can be paused, inspected and retried by operations |
| A stable identifier on every delivery | So a signal that is sent twice is taken once |
| A "get state" operation on every connector activity that starts work elsewhere | So a missed or late answer can be looked up at the deadline. See [Call another system](call-a-system.md) |

Signs that something is missing:

- A workflow contains a loop of "wait five minutes, ask, check".
- A workflow runs on a timer only to look whether something arrived.
- Two workflows use event names that differ by a hyphen or a capital letter.
- A run is resumed by an operator each time a message from a certain system comes in.

## Elsa 4 capabilities used

- **Event**: waits in the middle of a workflow for an event with a given name, or starts a workflow on it; the outputs are the event name and the payload.
- **Publish Event**: publishes an event by name with a payload and continues with Done. The event is delivered after the step is committed, to the runs that wait for that name and to the workflows that start on it.
- **HTTP Endpoint as a wait**: a path with parameters and Route values, so that one request resumes one run.
- **Standalone triggers**: HTTP, Event, Timer and Cron entry points that are managed apart from the diagram, created paused, with their own grants and delivery history.
- **Delay**, for the deadline next to the wait.

Event and Publish Event also show a Correlation id input, and Publish Event an option for an event that stays inside the publishing run. A host accepts or refuses these when the workflow is published. The business key in the name works on every host.

## Signs it is going wrong

- A diagram has a loop whose only content is a delay and a question.
- Many runs wake up at the same moment and most find nothing to do.
- An event resumes more than one run, or a run continues with another customer's data.
- Runs wait for months for an answer that was sent before they started to wait.
- An event payload holds a complete document or a complete policy.
- Nobody can say what happens when the answer never comes.

## Checks

- [ ] No loop exists whose body is a delay followed by a check on another system.
- [ ] Every Event that waits has a name that contains a business key, and Start new workflows is off.
- [ ] Every waiting HTTP Endpoint has a path parameter that is filled from Route values.
- [ ] The publisher and the waiting workflow build the event name from the same published definition.
- [ ] Every wait has a deadline path.
- [ ] Where the other party can answer at once, the wait starts on a path beside the request, not after it.
- [ ] Event payloads carry identifiers and results, not documents.
