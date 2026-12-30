# Offer a process over HTTP

## Problem

Another system must be able to start a process or ask for its result. For example, an intermediary submits a policy change, or a portal asks for a premium.

The process is a few business steps. The HTTP side is not: read the request, check it, decide when to answer, shape the answer, shape every failure answer. If you draw all of that in the same workflow as the process, nothing else can start the process. Each endpoint also gets its own way to answer.

## What Elsa 4 does for you

- **HTTP Endpoint** reads the request for you. It gives the body as parsed content, the values from the path as route data, and the headers and query values as the request.
- The host refuses a request that it cannot accept, before the workflow starts. A body that is not valid JSON, text or a multipart form gets 400. A content type that the host does not read gets 415. A body larger than the host allows gets 413. A route that no published workflow serves gets 404.
- If the workflow writes no answer, the endpoint answers for it. It answers 204 if the workflow finishes without a response. It answers 500 if the workflow faults. It answers 408 if the reply deadline of the host passes.
- A [standalone trigger](../glossary.md#standalone-trigger) for HTTP that waits for the response of the workflow answers 502 if the workflow ends without one. It answers 504 if the deadline passes. A standalone trigger that accepts and continues answers 202 by itself, with a delivery reference.
- The host removes the credential headers of the request before the workflow can read them.
- **Send HTTP test request** calls the published endpoint from the designer.

What Elsa does not do for you:

- one shape for every answer;
- the split between the endpoint and the process;
- the choice of when the caller gets the answer.

## Practice

**Keep the endpoint workflow thin: it receives, checks, gives the work to the process and answers. Keep the process apart from it. If the caller waits for the answer, the process is a reusable activity. If the work continues after the answer, the process is a workflow of its own.**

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
| The work waits for a person, an event or a date, or takes long | Accept and continue. Start the process with **Dispatch Workflow**. Answer 202 with a reference. Report the result later |
| The same process must also start on a schedule or an event | No trigger in the diagram: declared inputs, and one standalone trigger per way in |
| The request only reads data and returns it | No process: a plain API next to the host. See [Decide whether to orchestrate](../best-practices/decide-whether-to-orchestrate.md) |

## Why

- **Only HTTP can start a process that you draw inside the endpoint.** Then a schedule or a test needs a copy, and over time the copies become different.
- **A caller that waits holds its connection open.** The reply deadline of the host ends that wait. Write HTTP Response does not end the workflow. The wait of the caller can last until the run pauses or ends. So work that waits or takes long runs as its own workflow.
- **Failure answers are the same for every endpoint.** If the workflow draws them, each endpoint answers a failure in its own way. Then a response can say 200 while its body says that something failed. You do not draw a technical failure after each step. See [Separate refusals, exceptions and failures](../best-practices/refusals-exceptions-failures.md).
- **A question with no procedure does not need a run.** If a workflow serves lists and look-ups, each question costs a run and adds nothing.

## Rules

1. **The process does not know that HTTP started it.** It has declared inputs and outcomes. The endpoint uses that contract and nothing behind it. See [Split a large process](../best-practices/split-a-process.md) and [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
2. **Decide when the caller gets the answer.** If the work is short and never waits, answer when done. For everything else, accept and continue. Start the process. Answer 202 with a reference. Report the result later. See [Communicate with others outside the process](../best-practices/communicate-with-others.md).
3. **The workflow writes business answers. The endpoint answers for failures.** The workflow writes "Accepted", "not valid" and "rejected". It does not write "The workflow faulted". See [Separate refusals, exceptions and failures](../best-practices/refusals-exceptions-failures.md).
4. **One way in per workflow.** If a workflow must run on a schedule and on a request, it has no trigger in its diagram. It declares inputs. Each way in is a standalone trigger that fills them. If a process answers when done, it is a reusable activity. Each way in has its own thin workflow that uses it.
5. **Set access on the way in. Do not draw it in the workflow.** See [Control who may start, act, see and change](control-access.md).
6. **Keep a question that holds no process apart from processes.** For example, "give me the policy overview" reads data and returns it. Its first home is a plain API next to the host. If you build it as a workflow, keep it apart from the processes. [Decide whether to orchestrate](../best-practices/decide-whether-to-orchestrate.md) explains when you need no process.

## In the workflow

1. Create the endpoint workflow from the **HTTP request and response** starting point. Set **Path** and one method on **HTTP Endpoint**. Keep **Response mode** on "Wait for workflow response".
2. Set who may call. On **HTTP Endpoint**, in the advanced settings, switch **Authorize** on. Set **Policy** to the permission from the access matrix. See [Control who may start, act, see and change](control-access.md).
3. Leave **Request Timeout** and **Request Size Limit** empty, so the limits of the host apply. If this endpoint needs a lower limit than the host, set it. A higher value has no effect. A larger limit is a host setting.
4. Bind the outputs that you read later:
   - **Parsed Content** for the body;
   - **Route Data** for values from the path;
   - **Request** for headers and query values.
5. Validate the request once, here. See [Validate input and report errors](validate-input.md).
6. Give the work to the process.
   - Answer when done: use the process as a reusable activity. Connect its outcomes. Each outcome leads to one answer.
   - Accept and continue: use **Dispatch Workflow** with **Wait For Completion** off. Select the process from the list. Pass the declared inputs. Continue from **Dispatched**. If you do not set a [correlation id](../glossary.md#correlation-id), the dispatched run gets the correlation id of this run.
7. Answer with **Write HTTP Response**. Set **Status Code**. Give **Body** a value. The host sends an object or a list as JSON, and text as text. So you do not set **Content Type** for these.
8. Write one response per business answer. Do not write a response for a failure.
9. For a workflow with more than one way in, do not put the trigger in the diagram.
   - Declare the workflow inputs.
   - Publish the workflow.
   - Add each trigger under **Operate → Triggers**. Map the request or the schedule to the inputs. Authorize the trigger. Enable it.
   - A new trigger starts paused.
   - **Source access** is "Authenticated caller" by default. Set it to "Public endpoint" only for a public endpoint.
10. Do not write a check of the token in the workflow.
11. Try the published endpoint with **Send HTTP test request**. It runs the real workflow, so use test data.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A validation activity for requests | Activity | Scripts check a request, or "not valid" has more than one shape of findings. See [Validate input and report errors](validate-input.md) |
| One answer shape: an activity or a shared function that builds the standard body and headers | Activity | Every response carries the same script that builds headers, or two shapes of failure body are in use |
| Business permissions for endpoints | Permission | Workflow engineers copy a policy name from another endpoint. See [Control who may start, act, see and change](control-access.md) |
| Authentication of callers on the host, before the request reaches the endpoint | Host setting | Endpoint workflows start with steps that read the caller from a token |
| The base path of the HTTP routes | Host setting | Routes of one API start with different paths |
| The HTTP reply deadline (30 seconds unless changed) | Host setting | Callers that wait get 408, or nobody knows how long "answer when done" may take |
| The largest request body (1 MiB unless changed) | Host setting | Callers get 413 for requests the business expects |
| Standalone triggers in the host | Trigger | A diagram starts with two triggers that join, or the same process exists once for the schedule and once for the request |
| A plain API next to the host for questions that hold no process | Service | Endpoint workflows read data and return it, with no decision and no write |

If you ask for the answer shape, give these facts:

- the fields of a business answer;
- the shape of a finding;
- the headers that every answer carries;
- the endpoints that use it.

See [Catalogue of building blocks](../best-practices/building-blocks.md).

## Elsa 4 capabilities used

- **[HTTP Endpoint](../reference/activities/http/http-endpoint.md)**: a path and a method. It gives the request as outputs.
- **[HTTP Endpoint authorization](../reference/activities/http/http-endpoint.md)**: Authorize and Policy decide who may call the endpoint before the workflow starts.
- **[HTTP Endpoint request timeout and request size limit](../reference/activities/http/http-endpoint.md)**: a lower timeout or size limit for one endpoint. A higher value has no effect.
- **[HTTP Endpoint upload checks](../reference/activities/http/http-endpoint.md)**: file limits that the host checks before the workflow starts.
- **[Write HTTP Response](../reference/activities/http/write-http-response.md)**: the status code, the headers and a body of any JSON value. The host infers the content type from the body. It does not end the workflow.
- **Fixed answers for failures**: the host answers 500 for a fault, 408 for the deadline and 204 for no response. It answers 404 for no route. It answers 400, 413 or 415 for a body that it cannot accept.
- **Standalone triggers**: HTTP, Event, Timer and Cron triggers that you manage apart from the diagram. Each maps the request to inputs. An HTTP trigger also has a source access. You can enable or pause each one and see its delivery history.
- **Reusable activities**: the process drawn once, with declared inputs and outcomes, used as one step.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: starts the process as its own run, with or without waiting.
- **Send HTTP test request**: calls the published endpoint from the designer.

## Checks

- [ ] The endpoint workflow contains no business decision other than "is the request valid".
- [ ] The process behind the endpoint is a reusable activity or a workflow of its own.
- [ ] A workflow has at most one trigger in its diagram.
- [ ] No process exists twice, once behind an endpoint and once for a schedule.
- [ ] Every Write HTTP Response is a business answer.
- [ ] No Write HTTP Response answers for a technical failure.
- [ ] No response has a status that disagrees with its body.
- [ ] Every Write HTTP Response builds its body and headers with the shared answer shape.
- [ ] Dispatch Workflow starts every process that waits for a person, an event or a date.
- [ ] Every endpoint that dispatches its process answers 202 with a reference.
- [ ] No workflow reads a token to know who calls.
- [ ] No endpoint workflow only reads data and returns it.
