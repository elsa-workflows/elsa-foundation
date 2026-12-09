# Wait for something outside the workflow

## Problem

A process reaches a point where it can do nothing until something happens elsewhere. The policyholder pays the first premium. The bank confirms a direct debit mandate. Another department finishes its assessment. This can take a minute or three weeks.

The process must stop there and continue at the right moment, in the right run. If it asks "has it happened yet?" every few minutes, the diagram fills with a loop that is not part of the procedure, and thousands of runs do work while nothing happens. If the answer reaches the wrong run, one customer's payment activates another customer's policy.

## Practice

**Draw the wait as one step that names the event, and let the engine find the run by its business key.**

```mermaid
flowchart LR
    A[Send payment request] --> B[Wait: first premium paid]
    B --> C[Activate policy]
    P[Payment received for policy P-1042] -.->|"event: first premium paid, key: P-1042"| B
```

The wait is one box. The run is stored when it reaches the box and continues when the event for its key arrives. Nothing runs in between.

Five rules follow:

1. **A wait is a step, not a loop.** A waiting run does no work: its state is stored and it continues when a message for it arrives. A loop with a delay and a check does work in every run, on every pass.
2. **The event name says what happened. The correlation id says for which case.** The name is fixed: "first premium paid". The correlation id is the business key: the policy number. The wait and the publisher both fill it, and the engine resumes only the runs that wait for that name with that key.
3. **The wait is in place before the answer can come.** The engine does not hold an early event for you. An event is delivered to the runs that wait at the moment it is published, and it is not kept for a wait that starts later. The order in the diagram therefore matters. See "Keeping the answer from being missed" below.
4. **Every wait has a deadline, and the period is a decision.** A wait without a deadline is a run that can stay open for ever. Agree with the owner of the process how long this wait may last, and keep it as short as the business allows. A wait of minutes or hours needs nothing more. A wait of days or weeks makes the run a long-running one: a new version of the process is published while it waits, and what it read before the wait is old when it continues. See [Act when something takes too long](deadlines.md) and [Keep a process alive for days or months](long-running-process.md).
5. **A signal from outside the host comes in through a door that the host owns**: an HTTP call-back or a trigger. The workflow does not reach out to look for it.

## In the workflow

**Waiting for an event from another workflow:**

1. Add **Event** where the process must wait. Give it the fixed event name.
2. Fill its correlation id with the business key of this case, for example the policy number. The key is compared exactly, including upper and lower case, so take it from the same source on both sides.
3. Turn **Start new workflows** off. It is on when you add the activity, and an Event that may start a workflow is a start point, not a wait.
4. In the workflow that reports the event, add **Publish Event** with the same name, the same key as correlation id, and a small payload: identifiers and the result, not documents. A Publish Event without a correlation id resumes every run that waits for the name.
5. Read the payload field by field. Bind the input of the next step to the one field it needs, for example the paid amount. When a later step needs a fact from the payload, declare a typed variable for that fact and set it from the field. Do not put the whole payload in a variable: everything a run holds is stored with the run and shown in its history. See [Handle large or sensitive values](payloads.md).
6. Give the wait a deadline: let a second connection leave the step before the wait and go to a **Delay** with the agreed period. The path after the Delay is the "too late" procedure. [Act when something takes too long](deadlines.md) has the steps, and says what to do when the answer and the deadline come together.

**When the business key is the identity of the run:** set it once with **Set Correlation Id** at the start of the process and use the run's correlation id as the correlation id of the Event. A workflow that this run starts with **Dispatch Workflow** takes over the same correlation id, so it can publish its answer with its own run's correlation id and the key is not passed as an input. See [Keep process context through the steps](carry-context.md). An Event keeps the key it had when the wait started.

**Waiting for a call-back from another system:**

1. Add **HTTP Endpoint** in the middle of the workflow, with **Start new workflows** off.
2. Give it a path with the business key as a parameter, for example `mandates/{mandateId}/confirmed`, and fill **Route values** with the key of this run. Only a request for these values resumes this run.
3. Pass the address to the other system in the request that asks for the work.
4. Give the wait a deadline, in the same way as for an Event.

**Keeping the answer from being missed.** An answer that comes before the wait exists is not delivered to it. Use these three together:

1. Start the wait before you ask. Let two paths leave the step before the request: one starts the wait, the other sends the request. Do not put the wait behind the request on one line when the other party can answer at once.
2. Make the answer something that can be asked for again. The other party publishes the event again on request, or offers the result as a "get state" operation. A call-back that no run waits for is answered with 404, so a sender that retries delivers it later.
3. Recover through the deadline path. Before the deadline path treats the answer as missing, it asks the other party for the state once. An answer that was missed is found there.

**Starting a workflow on an event** is a different thing from waiting in one. Leave **Start new workflows** on, or attach the workflow to a standalone Event trigger. Both listen to the event name and start a new run for every event. A correlation id does not select which workflows start; the business key then travels in the payload.

## Provided by the .NET engineer

| What | Why |
|---|---|
| A published list of events: the name, which business key is the correlation id, and a named type for the payload | So the publisher and the waiting workflow agree without reading each other's diagram, and the waiting workflow picks fields of the payload by name |
| An adapter for every outside signal that is not an HTTP call: a queue message, a file that arrives, a change in a database | So the signal reaches the host as a call-back on a waiting HTTP Endpoint, or as a delivery to a trigger whose workflow publishes the event with its key. The workflow never polls |
| An application-owned event producer for a standalone Event trigger, with its own authorisation | So an event that starts work comes from a trusted source and can be paused, inspected and retried by operations |
| A stable identifier on every delivery | So a signal that is sent twice is taken once |
| A "get state" operation on every connector activity that starts work elsewhere, and a way to have an answer sent again | So a missed or late answer can be recovered. See [Call another system](call-a-system.md) |

## Elsa 4 capabilities used

- **Event**: waits in the middle of a workflow for an event with a given name, narrowed by a correlation id, or starts a workflow on the name; the outputs are the event name and the payload.
- **Publish Event**: publishes an event by name with a correlation id and a payload, and continues with Done. The event is saved with the step and delivered after it, at least once: to the waiting runs with that name and correlation id, and to the workflows that start on the name. It also has an option for an event that stays inside the publishing run.
- **Correlation**: **Set Correlation Id** sets the run's correlation id; a workflow started with Dispatch Workflow takes it over unless it is given another.
- **HTTP Endpoint as a wait**: a path with parameters and Route values, so that one request resumes one run.
- **Standalone triggers**: HTTP, Event, Timer and Cron entry points that are managed apart from the diagram, created paused, with their own grants and delivery history.
- **Delay**, for the deadline next to the wait.

## Signs it is going wrong

In the workflow or its runs. The process engineer redraws the workflow:

- A diagram has a loop whose only content is a delay and a question.
- Many runs wake up at the same moment and most find nothing to do.
- An event resumes more than one run, or a run continues with another customer's data.
- Runs wait for months for an answer that was sent before they started to wait.
- An event payload holds a complete document or a complete policy.
- Nobody can say what happens when the answer never comes.

A capability is missing. Ask the .NET engineer for it:

- A workflow runs on a timer only to look whether something arrived.
- Event names contain a policy number or another key.
- Two workflows write the same business key in different ways, for example with and without leading zeros.
- A run is resumed by an operator each time a message from a certain system comes in.

## Checks

- [ ] No loop exists whose body is a delay followed by a check on another system.
- [ ] Every Event that waits has a fixed name and a correlation id, and Start new workflows is off.
- [ ] Every Publish Event that answers one case has the same correlation id as the wait for that case.
- [ ] No event name contains a business key.
- [ ] Every waiting HTTP Endpoint has a path parameter that is filled from Route values.
- [ ] Every wait has a deadline path, and that path asks for the state before it treats the answer as missing.
- [ ] Where the other party can answer at once, the wait starts on a path beside the request, not after it.
- [ ] Event payloads carry identifiers and results, not documents.
