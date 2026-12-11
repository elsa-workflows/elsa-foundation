# Wait for something outside the workflow

## Problem

A process reaches a point where it can do nothing until something happens elsewhere. The policyholder pays the first premium. The bank confirms a direct debit mandate. Another department finishes its assessment. This can take a minute or three weeks.

The process must stop there and continue at the right moment, in the right run. If it asks "has it happened yet?" every few minutes, the diagram fills with a loop that is not part of the procedure, and thousands of runs do work while nothing happens. If the answer reaches the wrong run, one customer's payment activates another customer's policy.

## What you get without doing anything

- A run that reaches **Event**, **HTTP Endpoint** (in the middle of a workflow) or **Delay** is stored and does nothing until its message or its time comes. It survives a restart.
- **Publish Event** saves the event with the step and delivers it after the step, at least once, to the runs that wait for its name and to the workflows that start on its name.
- A waiting HTTP Endpoint resumes only the run whose route values match the request. A call-back that no run waits for is answered with 404.
- **Set Correlation Id** gives a run its business key, and a workflow started with **Dispatch Workflow** takes it over.

Not done for you: an event that is published before the wait exists is not kept for it. And nothing ends a wait whose answer never comes.

## Practice

**Draw the wait as one step that names the event, and let the engine find the run by its business key.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Send payment request] --> B[Wait: first premium paid]
    B --> C[Activate policy]
    P[Payment received for policy P-1042] -.->|"event: first premium paid, key: P-1042"| B
```

| The answer comes from | Wait with |
|---|---|
| Another workflow | **Event**, with the event name and the business key as correlation id |
| Another system that can call an address | **HTTP Endpoint** in the middle of the workflow, with the business key in the path |
| Another system that sends a message, a file or a change | An adapter that turns the signal into a call-back or an event |
| Nobody: a period must pass | **Delay** |

## Why

- **A wait is a step, not a loop.** A waiting run does no work: its state is stored and it continues when a message for it arrives. A loop with a delay and a check does work in every run, on every pass.
- **The name and the key do different work.** The name says what happened. The [correlation id](../glossary.md#correlation-id) says for which case. Mixed into one, every case needs its own event name, and the publisher must know which runs exist.
- **The engine does not hold an early event.** An event is delivered to the runs that wait at the moment it is published. The order in the diagram therefore matters.
- **A wait without a deadline can stay open for ever.** How long the wait lasts is for the business to say: a minute or three months costs the engine the same. What a long wait changes is what the run finds when it continues: values it read before the wait can be out of date.
- **The host owns the doors.** A workflow that reaches out to look for a signal polls. A signal that comes in through a door of the host can be checked, paused and retried.

## Rules

1. **Draw the wait as one step.** No loop with a delay and a check.
2. **The event name is fixed and says what happened; the correlation id is the business key.** The wait and the publisher both fill it, and the engine resumes only the runs that wait for that name with that key.
3. **The wait is in place before the answer can come.** See "Keeping the answer from being missed" below.
4. **Every wait has a deadline.** See [Act when something takes too long](deadlines.md) and [Keep a process alive for days or months](long-running-process.md).
5. **A signal from outside the host comes in through a door that the host owns**: an HTTP call-back or a trigger. The workflow does not reach out to look for it.
6. **An event is a contract.** Its name, its key and the fields of its payload change only with a new event name. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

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

**Starting a workflow on an event** is a different thing from waiting in one. Leave **Start new workflows** on, or attach the workflow to a [standalone](../glossary.md#standalone-trigger) Event trigger. Both listen to the event name and start a new run for every event. A correlation id does not select which workflows start; the business key then travels in the payload.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A published list of events: the name, which business key is the correlation id, and the fields of the payload | Agreement | Event names contain a policy number, or the waiting workflow cannot tell which fields the payload has |
| One agreed way to write each business key | Agreement | Two workflows write the same key in different ways, for example with and without leading zeros |
| An adapter for every outside signal that is not an HTTP call: a queue message, a file that arrives, a change in a database | Trigger | A workflow runs on a timer only to look whether something arrived, or an operator resumes a run each time a message comes in |
| A producer for a standalone Event trigger, owned by the application, with its own authorisation | Trigger | An event that starts work comes from a source nobody can pause, inspect or retry |
| A stable identifier on every delivery | Trigger | A signal that is sent twice is taken twice |
| A "get state" operation on every connector activity that starts work elsewhere, and a way to have an answer sent again | Connector activity | A deadline path cannot find out whether the answer was sent before the wait started. See [Call another system](call-a-system.md) |

When you ask for an adapter, name the signal, the event name or call-back address it must become, and which field of the signal is the business key.

## Elsa 4 capabilities used

- **[Event](../reference/activities/primitives/event.md)**: waits in the middle of a workflow for an event with a given name, or starts a workflow on the name; the outputs are the event name and the payload.
- **[Event correlation id](../reference/activities/primitives/event.md)**: narrows the wait to the event for one business key.
- **[Event match deadline](../reference/activities/primitives/event.md)**: limits until when an event may still resume the wait.
- **[Publish Event](../reference/activities/primitives/publish-event.md)**: publishes an event by name with a payload, and continues with Done. The event is saved with the step and delivered after it, at least once: to the waiting runs with that name, and to the workflows that start on the name.
- **[Publish Event correlation id](../reference/activities/primitives/publish-event.md)**: delivers the event only to the runs that wait with the same correlation id. It starts no new runs.
- **[Local event on Publish Event](../reference/activities/primitives/publish-event.md)**: an event that stays inside the publishing run.
- **[Set Correlation Id](../reference/activities/primitives/set-correlation-id.md)**: sets the run's correlation id; a workflow started with Dispatch Workflow takes it over unless it is given another.
- **[HTTP Endpoint as a wait](../reference/activities/http/http-endpoint.md)**: a path with parameters and Route values, so that one request resumes one run. It runs when the host serves wait routes; the default host does.
- **Standalone triggers**: HTTP, Event, Timer and Cron entry points that are managed apart from the diagram, created paused, with their own grants and delivery history.
- **[Delay](../reference/activities/scheduling/delay.md)**, for the deadline next to the wait.

## Checks

- [ ] No loop exists whose body is a delay followed by a check on another system.
- [ ] Every Event that waits has a fixed name.
- [ ] Every Event that waits has a correlation id.
- [ ] Every Event that waits has Start new workflows off.
- [ ] Every Publish Event that answers one case has the same correlation id as the wait for that case.
- [ ] No event name contains a business key.
- [ ] Every waiting HTTP Endpoint has a path parameter that is filled from Route values.
- [ ] Every wait has a deadline path.
- [ ] Every deadline path asks for the state before it treats the answer as missing.
- [ ] Where the other party can answer at once, the wait starts on a path beside the request, not after it.
- [ ] Event payloads carry identifiers and results, not documents.
- [ ] No variable holds a whole event payload.
- [ ] No workflow runs on a timer only to look whether something arrived.
- [ ] No run of the workflow has waited longer than the deadline on its wait.
