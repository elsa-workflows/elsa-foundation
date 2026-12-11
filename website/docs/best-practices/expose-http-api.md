# Offer a process over HTTP

## Problem

Another system must be able to start a process or ask for its result: an intermediary submits a policy change, a portal asks for a premium.

The process is a few business steps. The HTTP side is not: read the request, check it, decide when to answer, shape the answer, shape every error. When all of that is drawn in the same workflow as the process, the process cannot be started in any other way, and each endpoint grows its own way of answering.

## What you get without doing anything

- **HTTP Endpoint** reads the request for you: the body as parsed content, values from the path as route data, and headers and query values as the request.
- A request that cannot be accepted is refused before the workflow starts: a body that cannot be read as JSON or text gets 400, a body larger than the host allows gets 413, a route that no published workflow serves gets 404.
- When the workflow writes no answer, the endpoint answers for it: 204 when the workflow finishes without a response, 500 when the workflow faults, 408 when the host's reply deadline passes.
- A [standalone trigger](../glossary.md#standalone-trigger) for HTTP that waits for the workflow's response answers 502 when the workflow ends without one, and 504 when the deadline passes. One that accepts and continues answers 202 by itself, with a delivery reference.
- Credential headers of the request are removed before the workflow can read them.
- **Test HTTP request** calls the published endpoint from the designer.

What is not done for you: one shape for every answer, the split between the endpoint and the process, and the choice of when the caller gets the answer.

## Practice

**The endpoint workflow is thin: it receives, checks, hands over to the process and answers. The process is apart from it: a reusable activity when the caller waits for the answer, a workflow of its own when the work continues after the answer.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive change request] --> B{Is the request valid?}
    B -->|No| C[Answer: not valid, with findings]
    B -->|Yes| D[Start the policy change]
    D --> E[Answer: accepted, with reference]
```

| Situation | Use |
|---|---|
| The work is short and never waits | Answer when done: the process is a [reusable activity](../glossary.md#reusable-activity), and each of its outcomes leads to one answer |
| The work waits for a person, an event or a date, or takes long | Accept and continue: start the process with **Dispatch Workflow**, answer 202 with a reference, and report the result later |
| The same process must also start on a schedule or an event | No trigger in the diagram: declared inputs, and one standalone trigger per way in |
| The request only reads data and returns it | No process: a plain API next to the engine. See the [principles](principles.md) |

## Why

- **A process drawn inside the endpoint can only be started over HTTP.** A schedule or a test then needs a copy, and the copies drift apart.
- **A caller that waits holds its connection open.** The host's reply deadline ends that wait. Write HTTP Response does not end the workflow, and the caller's wait can last until the run pauses or ends. Work that waits or takes long therefore runs as its own workflow.
- **Failure answers are the same for every endpoint.** When the workflow draws them, each endpoint answers a failure in its own way, and a response can say 200 while its body says something failed. A technical failure is not drawn after each step. See the [principles](principles.md).
- **A question with no procedure does not need a run.** Serving lists and look-ups through a workflow costs a run per question and adds nothing.

## Rules

1. **The process does not know it was started over HTTP.** It has declared inputs and outcomes. The endpoint uses that contract and nothing behind it. See [Build a process from sub-processes](compose.md) and [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
2. **Decide when the caller gets the answer.** Answer when done if the work is short and never waits. Accept and continue for everything else: start the process, answer 202 with a reference, and report the result later. See [Report the result to whoever started the process](notify-the-caller.md).
3. **The workflow writes business answers. The endpoint answers for failures.** "Accepted", "not valid" and "rejected" are written by the workflow. "The workflow faulted" is not. See [Tell failure from rejection](fail-and-reject.md).
4. **One way in per workflow.** A workflow that must run on a schedule and on a request has no trigger in its diagram. It declares inputs, and each way in is a standalone trigger that fills them. A process that answers when done is a reusable activity, and each way in has its own thin workflow that uses it.
5. **Access is set on the way in, not drawn in the workflow.** See [Control who may start, act, see and change](control-access.md).
6. **A question that holds no process is kept apart from processes.** "Give me the policy overview" reads data and returns it. Its first home is a plain API next to the engine. If you build it as a workflow, keep it apart as the [principles](principles.md) describe.

## In the workflow

1. Create the endpoint workflow from the **HTTP request and response** starting point. Set **Path** and one method on **HTTP Endpoint**. Keep **Response mode** on "Wait for workflow response".
2. Set who may call. On **HTTP Endpoint**, in the advanced settings, switch **Authorize** on and set **Policy** to the permission from the access matrix. See [Control who may start, act, see and change](control-access.md).
3. Leave **Request timeout** and **Request size limit** empty, so the host's limits apply. Set them only when this endpoint needs another limit than the host's.
4. Bind the outputs you read later: **Parsed content** for the body, **Route data** for values from the path, **Request** for headers and query values.
5. Validate the request once, here. See [Validate input and report errors](validate-input.md).
6. Hand over to the process.
   - Answer when done: use the process as a reusable activity and connect its outcomes. Each outcome leads to one answer.
   - Accept and continue: use **Dispatch Workflow** with **Wait for completion** off, pick the process from the list, pass the declared inputs, and continue from **Dispatched**. The dispatched run takes over the [correlation id](../glossary.md#correlation-id) of this run unless you set one.
7. Answer with **Write HTTP Response**. Set **Status code** and give **Body** a value. An object or list is sent as JSON and text is sent as text, so you do not set **Content type** for these.
8. Write one response per business answer. Do not write a response for a failure.
9. For a workflow with more than one way in, leave the trigger out of the diagram. Declare the workflow inputs, publish, and add each trigger under **Operate → Triggers**: map the request or the schedule to the inputs, authorize and enable it. A trigger is created paused. For a caller that must be logged in, set **Source access** to "Authenticated caller".
10. Do not write a check of the token in the workflow.
11. Try the published endpoint with **Test HTTP request**. It runs the real workflow, so use test data.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A validation activity for requests | Activity | A request is checked in scripts, or "not valid" has more than one shape of findings. See [Validate input and report errors](validate-input.md) |
| One answer shape: an activity or a shared function that builds the standard body and headers | Activity | Every response carries the same script that builds headers, or two shapes of error body are in use |
| Business permissions for endpoints | Permission | A policy name is copied from another endpoint. See [Control who may start, act, see and change](control-access.md) |
| Authentication of callers on the host, before the endpoint is reached | Host setting | Endpoint workflows start with steps that read the caller from a token |
| The base path of the HTTP routes | Host setting | Routes of one API start with different paths |
| The HTTP reply deadline (30 seconds unless changed) | Host setting | Callers that wait get 408, or nobody knows how long "answer when done" may take |
| The largest request body (1 MiB unless changed) | Host setting | Callers get 413 for requests the business expects |
| Standalone triggers in the host | Trigger | A diagram starts with two triggers that join, or the same process exists once for the schedule and once for the request |
| A plain API next to the engine for questions that hold no process | Service | Endpoint workflows read data and return it, with no decision and no write |

When you ask for the answer shape, give the fields of a business answer, the shape of a finding, the headers every answer carries, and the endpoints that will use it. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **[HTTP Endpoint](../reference/activities/http/http-endpoint.md)**: path, method, and the request as outputs.
- **[HTTP Endpoint authorization](../reference/activities/http/http-endpoint.md)**: Authorize and Policy decide who may call the endpoint before the workflow starts. *Not yet run by the default host.*
- **[HTTP Endpoint request timeout and request size limit](../reference/activities/http/http-endpoint.md)**: limits for one endpoint that differ from the host's.
- **[HTTP Endpoint upload checks](../reference/activities/http/http-endpoint.md)**: file limits that are checked before the workflow starts.
- **[Write HTTP Response](../reference/activities/http/write-http-response.md)**: status code, body as any JSON value, content type inferred from the body, headers. It does not end the workflow.
- **Fixed answers for failures**: 500 for a fault, 408 for the deadline, 204 for no response, 404 for no route, 400 and 413 for a body that cannot be accepted.
- **Standalone triggers**: HTTP, Event, Timer and Cron triggers managed apart from the diagram, with input mapping, source access, enable and pause, and delivery history.
- **Reusable activities**: the process drawn once, with declared inputs and outcomes, used as one step.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: starts the process as its own run, with or without waiting.
- **Test HTTP request**: calls the published endpoint from the designer.

## Checks

- [ ] The endpoint workflow contains no business decision other than "is the request valid".
- [ ] The process behind the endpoint is a reusable activity or a workflow of its own.
- [ ] A workflow has at most one trigger in its diagram.
- [ ] No process exists twice, once behind an endpoint and once for a schedule.
- [ ] Every Write HTTP Response is a business answer.
- [ ] No Write HTTP Response answers for a technical failure.
- [ ] No response has a status that disagrees with its body.
- [ ] Every Write HTTP Response builds its body and headers with the shared answer shape.
- [ ] A process that waits for a person, an event or a date is started with Dispatch Workflow.
- [ ] Every endpoint that dispatches its process answers 202 with a reference.
- [ ] No workflow reads a token to find out who calls.
- [ ] No endpoint workflow only reads data and returns it.
