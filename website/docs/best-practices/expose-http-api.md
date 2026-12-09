---
id: expose-http-api
title: Offer a process over HTTP
principles: [diagram-is-the-procedure, failure-and-rejection-differ, no-process-no-workflow]
capabilities: [http-endpoint, write-http-response, http-endpoint-fault-mapping, standalone-triggers, dispatch-workflow]
evidence: field
---

# Offer a process over HTTP

## Problem

Another system must be able to start a process or ask for its result: an intermediary submits a policy change, a portal asks for a premium.

The process is a few business steps. The HTTP side is not: read the request, check it, decide when to answer, shape the answer, shape every error. When all of that is drawn in the same workflow as the process, the process cannot be started in any other way, and each endpoint grows its own way of answering.

## Practice

**The endpoint workflow is thin: it receives, checks, hands over to the process and answers. The process is a workflow of its own.**

```mermaid
flowchart LR
    A[Receive change request] --> B{Is the request valid?}
    B -->|No| C[Answer: not valid, with findings]
    B -->|Yes| D[Start the policy change]
    D --> E[Answer: accepted, with reference]
```

Five rules follow:

1. **The process does not know it was started over HTTP.** It has declared inputs and outcomes, so a schedule, another workflow or a test can start it too. See [Build a process from sub-processes](compose.md).
2. **Decide when the caller gets the answer.** Answer when done if the work is short and never waits. Accept and continue for everything else: start the process, answer 202 with a reference, and report the result later. See [Report the result to the caller](notify-the-caller.md).
3. **The workflow writes business answers. The endpoint answers for failures.** "Accepted", "not valid" and "rejected" are written by the workflow. "The workflow faulted" is not. See [Tell failure from rejection](fail-and-reject.md).
4. **One way in per workflow.** A workflow that must run on a schedule and on a request has no trigger in its diagram. It declares inputs, and each way in is a standalone trigger that fills them.
5. **A question that holds no process is kept apart from processes.** "Give me the policy overview" reads data and returns it. Its first home is a plain API next to the engine. If you build it as a workflow, keep it apart as the [principles](principles.md) describe.

## In the workflow

1. Create the endpoint workflow from the **HTTP request and response** starting point. Set **Path** and one method on **HTTP Endpoint**. Keep **Response mode** on "Wait for workflow response".
2. Bind the outputs you read later: **Parsed content** for the body, **Route data** for values from the path, **Request** for headers and query values.
3. Validate the request once, here. See [Validate input](validate-input.md).
4. Hand over to the process.
   - Answer when done: use the process as a reusable activity and connect its outcomes. Each outcome leads to one answer.
   - Accept and continue: use **Dispatch Workflow** with **Wait for completion** off, pass the declared inputs, and continue from **Dispatched**. The dispatched run takes over the correlation id of this run unless you set one.
5. Answer with **Write HTTP Response**. Set **Status code** and give **Body** a value. An object or list is sent as JSON and text is sent as text, so you do not set **Content type** for these.
6. Write one response per business answer. Do not write a response for a failure.
7. For a workflow with more than one way in, leave the trigger out of the diagram. Declare the workflow inputs, publish, and add each trigger under **Operate → Triggers**: map the request or the schedule to the inputs, authorize and enable it. A trigger is created paused.
8. For a caller that must be logged in, use a standalone HTTP trigger and set **Source access** to "Authenticated caller". Do not write a check of the token in the workflow.
9. Try the published endpoint with **Test HTTP request**. It runs the real workflow, so use test data.

What the caller gets when the workflow writes no answer:

| Situation | Answer |
|---|---|
| The workflow finishes without a response | 204 |
| The workflow faults | 500 |
| The host's request deadline passes | 408 |
| The body cannot be read as JSON or text | 400 |
| The body is larger than the host allows | 413 |
| No published workflow serves the route | 404 |

A standalone HTTP trigger that waits for the workflow's response answers 502 when the workflow ends without one and 504 when the deadline passes. One that accepts and continues answers 202 by itself, with a delivery reference.

## Provided by the .NET engineer

| What | Why |
|---|---|
| A validation activity for requests | So "not valid" is one step with one shape of findings. See [Validate input](validate-input.md) |
| A plain API for questions that hold no process | So lists, look-ups and documents are served without a run per question |
| The host's HTTP settings: the base path, the request deadline (30 seconds unless changed) and the largest body (1 MiB unless changed) | So "answer when done" has a known time limit and callers get the same limits everywhere |
| Authentication on the host, and the rules for who may call which route | A standalone HTTP trigger knows "authenticated" or "public". Finer rules belong to the host or the gateway in front of it |
| One answer shape: an activity or a shared function that builds the standard body and headers for an answer | So every endpoint reports findings and references the same way |
| The standalone trigger features in the host | So a workflow can have several ways in without a trigger in its diagram |

On the default host, publication refuses an HTTP Endpoint activity whose **Authorize** is on or whose **Policy**, **Request timeout** or **Request size limit** is set. These belong to the host and to standalone triggers there.

Signs that something is missing:

- Every endpoint workflow starts with the same steps that read the caller from a token.
- Every response carries the same script that builds headers.
- Endpoint workflows exist that read data and return it, with no decision and no write.
- Two shapes of error body are in use.

## Elsa 4 capabilities used

- **HTTP Endpoint**: path, method, the request as outputs, and upload limits that are checked before the workflow starts.
- **Write HTTP Response**: status code, body as any JSON value, content type inferred from the body, headers. It does not end the workflow.
- **Fixed answers for failures**: 500 for a fault, 408 for the deadline, 204 for no response, 404 for no route, 400 and 413 for a body that cannot be accepted.
- **Standalone triggers**: HTTP, Event, Timer and Cron triggers managed apart from the diagram, with input mapping, source access, enable and pause, and delivery history.
- **Dispatch Workflow**: starts the process as its own run, with or without waiting.
- **Test HTTP request**: calls the published endpoint from the designer.

Write HTTP Response does not end the workflow, but the caller's wait can last until the run pauses or ends. Work that takes long therefore belongs in a dispatched process, not after the response.

## Signs it is going wrong

- An endpoint workflow has tens of activities and most of them are responses.
- The same process exists twice: once behind the endpoint and once for the schedule.
- A diagram starts with two triggers that join.
- A response says 200 and its body says something failed.
- A response for "the other system did not answer" is drawn after every call.
- A caller waits for an answer while the workflow waits for a person.

## Checks

- [ ] The endpoint workflow contains no business decision other than "is the request valid".
- [ ] The process behind the endpoint can be started without HTTP.
- [ ] A workflow has at most one trigger in its diagram.
- [ ] Every Write HTTP Response is a business answer; none answers for a technical failure.
- [ ] No response has a status that disagrees with its body.
- [ ] A process that waits or runs long is dispatched and answered with 202.
- [ ] No workflow reads a token to find out who calls.
- [ ] No endpoint workflow only reads data and returns it.
