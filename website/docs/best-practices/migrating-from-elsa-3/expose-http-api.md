# Migrating from Elsa 3: HTTP endpoints

The Elsa 4 practice is on [Offer a process over HTTP](../expose-http-api.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

In Elsa 3, the HTTP Endpoint activity held everything about the way in:

- the route;
- authorization with a named policy;
- a request timeout;
- size limits with their own outcomes.

The workflow behind it did the rest by hand:

1. Read the caller from the token.
2. Get a schema and validate.
3. Call or dispatch the process.
4. Write a response on every branch. Each response had a script that builds the headers and a script that builds the body.

Three variants were common:

- a thin endpoint in front of an internal workflow;
- an endpoint that validates, dispatches and answers 202;
- an endpoint workflow that holds the whole process.

Scheduled jobs added a fourth variant: a Cron and an HTTP Endpoint joined in one diagram. With this variant, a person could also start the job by hand.

In one analysed setup of 220 definitions:

- 94 definitions had an HTTP endpoint, and 90 of those had authorization switched on;
- 81 definitions contained 293 hand-written responses. One header script had 81 copies;
- 41 of the 293 responses had a status that was different from what their body said. Three answered 200 on a path labelled as a 500;
- one endpoint workflow had 78 activities;
- 8 definitions read the caller from the token with the same three steps;
- the setup used two shapes of error body;
- 17 trigger definitions started batch jobs, 15 of them with a Cron. The scheduled ones joined the Cron and an HTTP endpoint in one diagram;
- one endpoint had authorization off and a policy name, so the policy did nothing;
- the definitions contained five response-header scripts as plain text, which never ran.

## How to recognise it

Search your export for:

- Definitions that contain an HTTP Endpoint. Count the activities and the responses in each.
- Endpoints with authorization off, and endpoints with authorization on and no policy.
- Definitions with two start triggers.
- Responses whose status is a literal and whose body contains another status number.
- Responses with headers built by a script. Count the distinct scripts.
- Endpoint definitions without a decision on business data and without a write. These are queries.
- Steps that read a token directly after the endpoint.
- Paths from the outcomes "Request too large", "File too large", "Invalid file extension" and "Invalid file MIME type".
- File responses and file downloads.

Sort the endpoints into three groups:

- starts a process;
- asks for a result that needs a process;
- asks for data only.

The third group is the list for the plain API.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Authorization and policy on the endpoint activity | The same Authorize and Policy on HTTP Endpoint, with a business permission as the policy. See [Control who may start, act, see and change](../control-access.md). Until the default host runs them, a standalone HTTP trigger with source access "Authenticated caller" |
| Steps in the workflow that read the token | Gone. The host identifies the caller |
| Cron and endpoint joined in one diagram | A workflow with declared inputs and two standalone triggers |
| Whole process in the endpoint workflow | A thin endpoint workflow, and the process as a reusable activity (answer when done) or as a separate workflow (accept and continue) |
| Response per failing branch | The fixed answers of the endpoint for failures |
| Header script on every response | One answer shape, supplied once |
| Size and file outcomes on the endpoint | Refused with 413 or 415 before the workflow starts. The default host does not yet run the size limit and file checks of the endpoint. Its host-wide body limit applies |
| Endpoint workflow that only reads data | A plain API outside the engine |

## What the converter does

- The converter changes HTTP Endpoint. The path must be a literal. The response mode becomes "Wait for workflow response".
- The converter keeps Authorize, Policy, the request timeout and the request size limit as they are. The Elsa 4 practice keeps them on the endpoint. The default host does not run them yet. It refuses to publish an endpoint that has them set. So, until the default host runs them, clear them. Plan a standalone HTTP trigger before you publish.
- The converter changes a request size limit and gives a warning: a request that is too large has no outcome (`ELS3-BEHAVIOUR-REQUEST-SIZE-NO-OUTCOME`). The converter refuses a path from one of the four size and file outcomes.
- The converter keeps file limits. The default host does not check them yet. For a limit above 1 MiB, the converter gives a warning (`ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE`).
- The converter changes Write HTTP Response. The content becomes the body, and the response headers become headers. An object can have a JSON content type that Elsa 3 did not match exactly. The converter then gives a warning (`ELS3-BEHAVIOUR-HTTP-RESPONSE-JSON-VARIANT`). The converter refuses an object with a content type that is not JSON, or with a computed content type (`ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`).
- A file response and a file download have no counterpart (`ELS3-ACTIVITY-NO-COUNTERPART`).
- The converter checks a diagram with two start triggers against the start rules of an Elsa 4 flowchart. It can refuse the diagram (`ELS3-ACTIVITY-GRAPH-START-AMBIGUOUS`, `ELS3-ACTIVITY-GRAPH-START-TRIGGER-MISPLACED`).
- The converter keeps responses with a contradicting status as they are. The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Sort the endpoints: starts a process, needs a process to answer, data only | Workflow engineer, with an architect |
| Build the plain API for the data-only endpoints | Platform team |
| Decide how the host authenticates callers, and where the finer rules are | Architect and the platform team |
| For each scheduled job: remove the triggers from the diagram, declare inputs, create the triggers | Workflow engineer, with the operator |
| Agree one answer shape and supply it | Platform team and workflow engineer |
| For each endpoint: move the process out. Keep receive, validate, give the work to the process, answer | Workflow engineer |
| Correct every response whose status is different from what its body says. Remove responses for failures | Workflow engineer |
| Replace file responses and downloads with an activity or the plain API | Platform team |

A sound order is:

1. Authentication and triggers, because converted endpoints do not publish without them.
2. The data-only endpoints.
3. The endpoint workflows. Do the largest first.
