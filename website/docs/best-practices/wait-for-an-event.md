# Wait for something outside the workflow

## Problem

A workflow reaches a point where it can do nothing until something happens in another place. For example, the policyholder pays the first premium. Or the bank confirms a direct debit mandate. Or another department completes its assessment. This can take a minute or three weeks.

The workflow must stop there and continue at the correct moment, in the correct run. Sometimes a workflow asks "did it happen?" every few minutes. Then the diagram fills with a loop that is not part of the procedure. Thousands of runs do work while nothing happens. If the answer goes to the wrong run, the payment of one customer activates the policy of another customer.

## What Elsa 4 does for you

- A run can reach **Event**, **HTTP Endpoint** (in the middle of a workflow) or **Delay**. Then the host stores the run. The run does nothing until its message or its time comes. It continues after a restart.
- **Publish Event** saves the event with the step. After the step, it delivers the event at least once. It delivers to the runs that wait for its name. An event without a correlation id also goes to the workflows that start on its name. A local event reaches only the waits of its own run and starts no workflow.
- A waiting HTTP Endpoint continues only the run whose route values match the request. If no run waits for a call-back, the host answers with 404.
- **Set Correlation Id** gives a run its business key. A workflow that **Dispatch Workflow** starts gets the same key.

Elsa does not do this for you: if an event is published before the wait exists, the host does not keep it for the wait. And nothing ends a wait whose answer never comes.

## Practice

**Draw the wait as one step that names the event. Let the host find the run by its business key.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Send payment request] --> B[Wait: first premium paid]
    B --> C[Activate policy]
    P[Payment received for policy P-1042] -.->|"event: first premium paid, key: P-1042"| B
```

| The answer comes from | Wait with |
|---|---|
| Another workflow | **Event**, with the event name, and the business key as correlation id |
| Another system that can call an address | **HTTP Endpoint** in the middle of the workflow, with the business key in the path |
| Another system that sends a message, a file or a change | An adapter that changes the signal into a call-back or an event |
| Nobody: a period must pass | **Delay** |

## Why

- **A wait is a step, not a loop.** A waiting run does no work. The host stores its state, and the run continues when a message for it arrives. A loop with a delay and a check does work in each run, on each pass.
- **The name and the key do different work.** The name says what happened. The [correlation id](../glossary.md#correlation-id) says for which case. If you mix them into one, each case needs its own event name, and the publisher must know which runs exist.
- **The host does not keep an early event.** The host delivers an event to the runs that wait at the moment of publication. So the order in the diagram is important.
- **A wait without a deadline can stay open for ever.** The business decides how long the wait lasts. A minute or three months costs the host the same. But after a long wait, the run can find changed data: values that it read before the wait can be out of date.
- **The host owns the doors.** If a workflow goes out to search for a signal, it polls. If a signal arrives through a door of the host, you can check it, pause it and retry it.

## Rules

1. **Draw the wait as one step.** Do not draw a loop with a delay and a check.
2. **The event name is fixed and says what happened. The correlation id is the business key.** The wait and the publisher both fill it. The host continues only the runs that wait for that name with that key.
3. **The wait exists before the answer can come.** See "Keeping the answer from being missed" below.
4. **Each wait has a deadline.** See [Act when something takes too long](deadlines.md) and [Keep a process alive for days or months](long-running-process.md).
5. **A signal from outside the host arrives through a door that the host owns**: an HTTP call-back or a trigger. The workflow does not go out to search for it.
6. **An event is a contract.** Its name, its key and the fields of its payload change only with a new event name. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## In the workflow

**Waiting for an event from another workflow:**

1. Add **Event** where the workflow must wait. Give it the fixed event name.
2. Fill its correlation id with the business key of this case, for example the policy number.
3. The host compares the key exactly, with upper case and lower case. So take the key from the same source on the two sides.
4. Set **Start new workflows** to off. It is on when you add the activity. An Event that can start a workflow is a start point, not a wait.
5. In the workflow that reports the event, add **Publish Event**. Give it the same name and the same key as correlation id.
6. Give the Publish Event a small payload: identifiers and the result, not documents. A Publish Event without a correlation id continues each run that waits for the name.
7. Read the payload field by field. Bind the input of the next step to the one field that it needs, for example the paid amount.
8. If a later step needs a fact from the payload, declare a typed variable for that fact. Set the variable from the field.
9. Do not put the full payload in a variable. The host stores all data of a run with the run and shows it in the history of the run. See [Keep large and sensitive values safe](payloads.md).
10. Give the wait a deadline. Connect a second path from the step before the wait to a **Delay** with the agreed period. The path after the Delay is the "too late" procedure.
11. [Act when something takes too long](deadlines.md) has the steps. It also says what to do when the answer and the deadline come at the same time.

**When the business key is the identity of the run:** set it at the start with **Set Correlation Id**. Use the correlation id of the run as the correlation id of the Event. A workflow that this run starts with **Dispatch Workflow** gets the same correlation id. So that workflow can publish its answer with the correlation id of its own run. You do not give the key as an input. See [Keep process context through the steps](carry-context.md). An Event keeps the key that it had when the wait started.

**Waiting for a call-back from another system:**

1. Add **HTTP Endpoint** in the middle of the workflow. Set **Start new workflows** to off.
2. Give it a path with the business key as a parameter, for example `mandates/{mandateId}/confirmed`.
3. Fill **Route values** with the key of this run. Only a request for these values continues this run.
4. Give the address to the other system in the request that asks for the work.
5. Give the wait a deadline, in the same way as for an Event.

**Keeping the answer from being missed.** If an answer comes before the wait exists, the host does not deliver it to the wait. Use these three together:

1. Start the wait before you ask. Let two paths leave the step before the request. One path starts the wait, and the other path sends the request. If the other party can answer immediately, do not put the wait after the request on one line.
2. Make the answer something that you can ask for again. The other party publishes the event again on request, or offers the result as a "get state" operation. If no run waits for a call-back, the host answers with 404. Then a sender that retries delivers it later.
3. Recover through the deadline path. Before the deadline path treats the answer as missing, it asks the other party for the state once. That is where it finds a missed answer.

**Starting a workflow on an event** is different from a wait in a workflow. Keep **Start new workflows** on, or bind the workflow to a [standalone](../glossary.md#standalone-trigger) Event trigger. Both listen to the event name and start a new run for each event. A correlation id does not select which workflows start, and an event published with a correlation id starts no workflow. To start workflows, publish without a correlation id and put the business key in the payload.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A published list of events: the name, the business key that is the correlation id, and the fields of the payload | Agreement | Event names contain a business key, for example a policy number. Or the waiting workflow does not know which fields the payload has |
| One agreed way to write each business key | Agreement | Two workflows write the same key in different ways, for example with and without leading zeros |
| An adapter for each outside signal that is not an HTTP call: a queue message, a file that arrives, a change in a database | Trigger | A workflow runs on a timer only to see if something arrived. Or an operator continues a run each time a message arrives |
| A producer for a standalone Event trigger, owned by the application, with its own authorisation | Trigger | An event that starts work comes from a source that nobody can pause, inspect or retry |
| A stable identifier on each delivery | Trigger | The host takes a signal twice when the sender sends it twice |
| A "get state" operation on each connector activity that starts work in another system, and a way to get an answer again | Connector activity | A deadline path cannot know if the answer came before the wait started. See [Call another system](call-a-system.md) |

When you ask for an adapter, name the signal. Name the event name or the call-back address that it must become. Name the field of the signal that is the business key.

## Elsa 4 capabilities used

- **[Event](../reference/activities/primitives/event.md)**: waits in a workflow for an event with a given name, or starts a workflow on the name. Its outputs are the event name and the payload.
- **[Event correlation id](../reference/activities/primitives/event.md)**: limits the wait to the event for one business key. An event without a correlation id still continues it.
- **[Event match deadline](../reference/activities/primitives/event.md)**: sets the last moment when an event can still continue the wait.
- **[Publish Event](../reference/activities/primitives/publish-event.md)**: publishes an event by name with a payload and continues with Done. The host saves the event with the step and delivers it after the step, at least once. It goes to the runs that wait for that name. An event without a correlation id also goes to the workflows that start on the name. A local event reaches only the waits of its own run and starts no workflow.
- **[Publish Event correlation id](../reference/activities/primitives/publish-event.md)**: delivers the event only to the runs that wait with the same correlation id. It starts no new runs.
- **[Local event on Publish Event](../reference/activities/primitives/publish-event.md)**: an event that stays in the run that publishes it.
- **[Set Correlation Id](../reference/activities/primitives/set-correlation-id.md)**: sets the correlation id of the run. A workflow that Dispatch Workflow starts gets the same id, unless it is given a different one.
- **[HTTP Endpoint as a wait](../reference/activities/http/http-endpoint.md)**: a path with parameters and Route values lets one request continue one run. It runs when the host serves wait routes. The default host does.
- **Standalone triggers**: HTTP, Event, Timer and Cron triggers live apart from the diagram. A new trigger is paused. Each trigger has its own grants and delivery history.
- **[Delay](../reference/activities/scheduling/delay.md)**: the deadline next to the wait.

## Checks

- [ ] No loop exists whose body is a delay and then a check on another system.
- [ ] Each Event that waits has a fixed name.
- [ ] Each Event that waits has a correlation id.
- [ ] Each Event that waits has Start new workflows off.
- [ ] Each Publish Event that answers one case has the same correlation id as the wait for that case.
- [ ] No event name contains a business key.
- [ ] Each waiting HTTP Endpoint has a path parameter that gets its value from Route values.
- [ ] Each wait has a deadline path.
- [ ] Each deadline path asks for the state before it treats the answer as missing.
- [ ] If the other party can answer immediately, the wait starts on a path next to the request, not after it.
- [ ] Event payloads contain identifiers and results, not documents.
- [ ] No variable holds a full event payload.
- [ ] No workflow runs on a timer only to see if something arrived.
- [ ] No run of the workflow has waited longer than the deadline on its wait.
