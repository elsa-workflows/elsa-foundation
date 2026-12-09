---
id: migrate-hand-off-between-domains
title: "Migrating from Elsa 3: hand-offs between domains"
practice: hand-off-between-domains
---

# Migrating from Elsa 3: hand-offs between domains

The Elsa 4 practice is on [Start work in another domain and learn the result](../hand-off-between-domains.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In an Elsa 3 setup with several domains, each domain typically has its own set of workflows, and one domain reaches another over HTTP, also when both run on the same engine. Three shapes occur:

1. A generic "cross-domain connector" workflow, used as an activity. The caller passes a connector key, a path as a string and a message it built itself with a transformation.
2. A small workflow that is dispatched without waiting and then posts to the other domain's public intake. The intake answers "accepted" and dispatches its own process. Nobody waits for anybody.
3. An internal endpoint on the receiving side that runs the same process synchronously and returns its output.

The correlation id was not passed to a dispatched workflow unless the caller set it, so callers passed it as an input or in a header and rebuilt it on the other side.

In one analysed setup of 220 definitions:

- 6 definitions made 10 cross-domain calls through one generic connector workflow, and 2 endpoints received them;
- one domain started a transaction in another through that domain's public intake and never learned the outcome. The dispatch result was stored in a variable that no expression read, the intake answered 202, and a failure faulted the dispatched run only;
- that hand-off ran after the step that reported the result to the caller, so its result could not be part of the report;
- a synchronous internal endpoint for the same work existed and was used by one calling domain and not by the other;
- callers built the other domain's query themselves and selected a connector key and a path string;
- the generic connector's output for a failed connection read a variable that was declared nowhere.

## How to recognise it

Search your export for:

- HTTP calls whose address is on your own host or belongs to another domain of the same installation.
- A reusable definition named after connecting domains, with a connector key and a path among its inputs.
- Endpoints whose path or name marks them as internal, and who calls them.
- Dispatch Workflow activities whose target only makes an HTTP call.
- Dispatch results captured into a variable. Search for a read of that variable.
- Transformations in one domain that produce another domain's message or query.
- A correlation id passed as an input, in a header or inside a context object.

For each hand-off, record: who asks, what is asked, what comes back, which answers are possible, and whether the caller acts on the answer. A hand-off where the last entry is "no" is a finding on its own.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| HTTP call to another workflow on the same host | Dispatch Workflow |
| Dispatch without waiting where the caller needs the result | Dispatch Workflow that waits for completion, or an Event for the result |
| Generic cross-domain connector with key, path and hand-built message | One workflow per request on the same host; one connector activity per operation for another host |
| Internal endpoint that only serves other workflows | Removed; the workflow behind it is dispatched |
| Correlation id passed as input or header | Carried by the engine to the dispatched run |
| Result checked by reading a status in a response body | Outcomes of Dispatch Workflow and a named result output |

## What the converter does

- Send HTTP Request converts, also when it calls your own host. The converter does not turn an HTTP call into a dispatch.
- A literal Authorization value is not carried over (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`). A computed one converts with the advice to use a connection (`ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`).
- Dispatch Workflow and Execute Workflow become Dispatch Workflow. A captured result of a dispatch becomes a capture of the child's outputs. The old Done connection maps to Dispatched, Completed and Faulted.
- A dispatched workflow in Elsa 4 takes the caller's correlation id when the activity gives none.
- Event and Publish Event convert. What Elsa 3 returned as the result of Event is the payload in Elsa 4.
- The generic connector workflow converts as a reusable activity. Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the hand-offs: caller, request, result, answers, and whether the caller acts on the answer | Process engineer, with the owners of both domains |
| Decide per hand-off: same host or another host, wait or answer later | Process engineer and .NET engineer |
| Per receiving domain: publish one workflow per request with typed inputs and outputs | Process engineer of that domain |
| Replace HTTP calls to the own host by Dispatch Workflow and remove the internal endpoints | Process engineer |
| Build connector activities and connections for domains on another host | .NET engineer |
| Give every hand-off a path for each answer, placed before the result is reported | Process engineer |
| Remove the correlation id from inputs, headers and context objects | Process engineer |

A sound order is: fix the hand-offs whose result is never learned first, because those hide failures today, then replace the generic connector request by request.
