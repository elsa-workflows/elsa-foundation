# Migrating from Elsa 3: HTTP endpoints

The Elsa 4 practice is on [Offer a process over HTTP](../expose-http-api.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3 the HTTP Endpoint activity carried everything about the way in: the route, authorization with a named policy, a request timeout and size limits with their own outcomes. The workflow behind it did the rest by hand:

1. Read the caller from the token.
2. Fetch a schema and validate.
3. Call or dispatch the process.
4. Write a response on every branch, each with a script that builds the headers and a script that builds the body.

Three variants were common: a thin endpoint over an internal workflow, an endpoint that validates, dispatches and answers 202, and an endpoint workflow that holds the whole process. Scheduled jobs added a fourth: a Cron and an HTTP Endpoint joined in one diagram, so the job could also be started by hand.

In one analysed setup of 220 definitions:

- 94 definitions had an HTTP endpoint, and 90 of those had authorization switched on;
- 293 responses were written by hand in 81 definitions, and one header script was copied 81 times;
- 41 of the 293 responses had a status that contradicted their body. Three answered 200 on a path that was labelled as a 500;
- one endpoint workflow had 78 activities;
- 8 definitions read the caller from the token with the same three steps;
- two shapes of error body were in use;
- 17 trigger definitions started batch jobs, 15 of them with a Cron, and the scheduled ones joined the Cron and an HTTP endpoint in one diagram;
- one endpoint had authorization off and a policy filled in, so the policy did nothing;
- five response-header scripts were stored as plain text and never ran.

## How to recognise it

Search your export for:

- Definitions that contain an HTTP Endpoint. Count the activities and the responses in each.
- Endpoints with authorization off, and endpoints with authorization on and no policy.
- Definitions with two start triggers.
- Responses whose status is a literal and whose body carries another status number.
- Responses with headers built by a script. Count the distinct scripts.
- Endpoint definitions without a decision on business data and without a write: these are queries.
- Steps that read a token directly after the endpoint.
- Connections from the outcomes "Request too large", "File too large", "Invalid file extension" and "Invalid file MIME type".
- File responses and file downloads.

Sort the endpoints into three groups: starts a process, asks for a result that needs a process, asks for data only. The third group is the list for the plain API.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Authorization and policy on the endpoint activity | The same Authorize and Policy on HTTP Endpoint, with the policy a business permission; see [Control who may start, act, see and change](../control-access.md). Until the default host runs them, a standalone HTTP trigger with source access "Authenticated caller" |
| Token-reading steps in the workflow | Gone; the host identifies the caller |
| Cron and endpoint joined in one diagram | A workflow with declared inputs and two standalone triggers |
| Whole process in the endpoint workflow | A thin endpoint workflow, and the process as a reusable activity (answer when done) or a workflow of its own (accept and continue) |
| Response per failing branch | The endpoint's fixed answers for failures |
| Header script on every response | One answer shape, provided once |
| Size and file outcomes on the endpoint | Refused before the workflow starts, with 413 or 415. The default host does not yet run the endpoint's own size limit and file checks; its host-wide body limit applies |
| Endpoint workflow that only reads data | A plain API outside the engine |

## What the converter does

- HTTP Endpoint converts. The path must be a literal. The response mode becomes "Wait for workflow response".
- Authorize, Policy, the request timeout and the request size limit are carried over as they are. The Elsa 4 practice keeps them on the endpoint. The default host does not run them yet and refuses to publish an endpoint that has them set, so until it does, clear them and plan a standalone HTTP trigger before you publish.
- A request size limit converts with a warning that an oversized request has no outcome (`ELS3-BEHAVIOUR-REQUEST-SIZE-NO-OUTCOME`). A connection from one of the four size and file outcomes is refused.
- File limits are carried over. The default host does not check them yet. A limit above 1 MiB converts with a warning (`ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE`).
- Write HTTP Response converts: content becomes the body and response headers become headers. An object with a JSON content type that Elsa 3 did not match exactly converts with a warning (`ELS3-BEHAVIOUR-HTTP-RESPONSE-JSON-VARIANT`). An object with a non-JSON or computed content type is refused (`ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`).
- A file response and a file download have no counterpart (`ELS3-ACTIVITY-NO-COUNTERPART`).
- A diagram with two start triggers is judged by the start rules of an Elsa 4 flowchart and can be refused (`ELS3-ACTIVITY-GRAPH-START-AMBIGUOUS`, `ELS3-ACTIVITY-GRAPH-START-TRIGGER-MISPLACED`).
- Responses with a contradicting status convert as they are. Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Sort the endpoints: starts a process, needs a process to answer, data only | Workflow engineer, with an architect |
| Build the plain API for the data-only endpoints | Platform team |
| Decide how callers are authenticated and where finer rules live | Architect and the platform team |
| Per scheduled job: remove the triggers from the diagram, declare inputs, create the triggers | Workflow engineer, with operations |
| Agree one answer shape and provide it | Platform team and workflow engineer |
| Per endpoint: move the process out, keep receive, validate, hand over, answer | Workflow engineer |
| Correct every response whose status contradicts its body; remove responses for failures | Workflow engineer |
| Replace file responses and downloads by an activity or the plain API | Platform team |

A sound order is: authentication and triggers first, because converted endpoints do not publish without them; then the data-only endpoints; then the endpoint workflows, largest first.
