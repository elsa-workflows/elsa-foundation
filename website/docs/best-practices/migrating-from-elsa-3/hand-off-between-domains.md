# Migrating from Elsa 3: hand-offs between domains

The Elsa 4 practice is on [Start work in another domain and learn the result](../hand-off-between-domains.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In an Elsa 3 setup with several domains, each domain typically has its own set of workflows. One domain calls another over HTTP, also when both domains run on the same engine. Three shapes happen:

1. A generic "cross-domain connector" workflow, used as an activity. The caller gives a connector key, a path as a string and a message. The caller makes that message itself with a transformation.
2. A small workflow that the caller dispatches without a wait. That workflow posts to the public intake of the other domain. The intake answers "accepted" and dispatches its own workflow. Nobody waits for anybody.
3. An internal endpoint on the receiving side. It runs the same work synchronously and returns its output.

Elsa 3 did not give the correlation id to a dispatched workflow if the caller did not set it. So callers gave it as an input or in a header, and made it again on the other side.

In one analysed setup of 220 definitions:

- 6 definitions made 10 cross-domain calls through one generic connector workflow, and 2 endpoints received them;
- one domain started a transaction in another domain through the public intake of that domain and never learned the outcome. A variable kept the dispatch result, but no expression read that variable. The intake answered 202, and a failure faulted only the dispatched run;
- that hand-off ran after the step that reported the result to the caller, so the report could not contain its result;
- a synchronous internal endpoint for the same work existed. One calling domain used it, and the other did not;
- callers made the query of the other domain themselves and selected a connector key and a path string;
- the output of the generic connector for a failed connection read a variable that no definition declared.

## How to recognise it

Search your export for:

- HTTP calls whose address is on your own host or belongs to another domain of the same installation.
- A reusable definition with a name about connecting domains, with a connector key and a path among its inputs.
- Endpoints whose path or name marks them as internal, and the workflows that call them.
- Dispatch Workflow activities whose target only makes an HTTP call.
- Dispatch results captured into a variable. Search for a read of that variable.
- Transformations in one domain that make the message or the query of another domain.
- A correlation id given as an input, in a header or in a context object.

For each hand-off, record these items:

- who asks;
- what the caller asks;
- what comes back;
- which answers are possible;
- if the caller acts on the answer.

If the last item is "no", the hand-off is a finding on its own.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| HTTP call to another workflow on the same host | Dispatch Workflow |
| Dispatch without a wait where the caller needs the result | Dispatch Workflow that waits for completion, or an Event for the result |
| Generic cross-domain connector with key, path and hand-made message | One workflow for each request on the same host; one connector activity for each operation on another host |
| Internal endpoint that only other workflows call | Removed; the caller dispatches the workflow behind it |
| Correlation id given as input or header | The host gives it to the dispatched run |
| Caller reads a status in a response body to check the result | Outcomes of Dispatch Workflow and a named result output |

## What the converter does

- Send HTTP Request converts, also when it calls your own host. The converter does not change an HTTP call into a dispatch.
- The converter does not copy a literal Authorization value (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`). A computed value converts with the advice to use a connection (`ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`).
- Dispatch Workflow and Execute Workflow become Dispatch Workflow. A captured result of a dispatch becomes a capture of the outputs of the child. The path from the old outcome Done now leaves from Dispatched, Completed and Faulted.
- In Elsa 4, a dispatched workflow takes the correlation id of the caller when the activity gives none.
- Event and Publish Event convert. Elsa 3 returned a result from Event. In Elsa 4, that result is the payload.
- The generic connector workflow converts as a reusable activity. The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the hand-offs: caller, request, result, answers, and if the caller acts on the answer | Workflow engineer, with the owners of both domains |
| Decide for each hand-off: same host or another host, wait or answer later | Workflow engineer and the platform team |
| For each receiving domain: publish one workflow for each request, with typed inputs and outputs | Workflow engineer of that domain |
| Replace HTTP calls to the own host with Dispatch Workflow, and remove the internal endpoints | Workflow engineer |
| Make connector activities and connections for domains on another host | Platform team |
| Give each hand-off a path for each answer, before the step that reports the result | Workflow engineer |
| Remove the correlation id from inputs, headers and context objects | Workflow engineer |

A sound order is:

1. Fix the hand-offs that never learn their result. Those hand-offs hide failures today.
2. Replace the generic connector, one request at a time.
