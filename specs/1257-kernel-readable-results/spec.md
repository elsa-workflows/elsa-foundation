# Feature Specification: Activity results a workflow reads on the kernel host

**Feature Branch**: `agent/claude/6804-readable-results`

**Created**: 2026-12-11

**Status**: Implemented — draft PR, 2026-12-11

**Input**: Part of initiative #3052. On 2026-12-11 the owner decided that the workflow kernel is the source of truth:
what Studio offers must work on the default host. The generated activity reference (#6804,
`tools/docs/reference/README.md` on branch `agent/claude/6804-reference`) lists the activity outputs Studio offers and
the default (kernel) host refuses to read. This specification covers those reads, except the HTTP Endpoint's `Files`
and `File` (spec 1258) and the activities the default host does not run.

## Problem

A workflow reads another activity's result through an output (`StatusCode`), a member of one (`Request.method`) or the
whole result. The kernel mapper (`NativeActivityShapes.cs`) maps each read to a path in the Native activity's result,
and refuses a read it has no path for. Today it refuses:

| Activity | Refused read | Why |
|---|---|---|
| Write HTTP Response | `StatusCode`, `Headers`, `Body`, `ContentType`, the whole result | no entry |
| Send HTTP Request | the whole result | Native's result is `{ StatusCode, Headers, Body }`, the designer's `{ statusCode, responseBody, responseHeaders }` |
| Cron | the whole result | Native's is `{ Expression }`, the designer's `{ expression }` |
| Timer | the whole result | Native's is `{ Interval }`, the designer's `{ interval }` |
| Run JavaScript | the whole result | Native's is `{ Value }`, the designer's `{ value }`, left out when null |
| HTTP Endpoint | `Request` and its members, except `method` | Native's request has a full path, lower-case header names with joined values, joined query values and a parsed body; the designer's has the endpoint-relative path, arrays of values and the body as text |

Example: a workflow writes a response with Write HTTP Response, then logs `{{ WriteHttpResponse1.StatusCode }}`.
Studio offers the output. The default host refuses to publish the workflow.

## Decisions

### D1. The designer's shape is the contract

A read returns the JSON the designer activity's result type serializes to on the designer runtime: camelCase member
names, null members written, unless the type leaves them out. Where the Native result differs, the Native activity
returns the designer's shape. The mapper does not document a difference instead.

### D2. A `DesignerResult` input selects the shape

The Native activities keep their own result for Native-authored workflows and the Native checks, which read
`Value`, `Interval` and the like. Each of the six activities gets a `DesignerResult` input, as Send HTTP Request already
has (spec 1250). The mapper binds it to `true` on every published node. With it on, the activity completes with the
designer's shape:

- **Write HTTP Response**: `{ statusCode, headers, body, contentType }`. `statusCode` is the status sent: a value below
  1 is 200, as on the designer runtime, and the response is sent with it. `headers` holds each authored header under
  its authored name, its value as an array of one string. `contentType` is the authored content type, null when none
  is set; the response still infers one.
- **Send HTTP Request**: `{ statusCode, responseBody, responseHeaders }`. Without a response (timeout or failure) each
  member is null, as the designer's `NoResponse`. A body over the host's bound gives a null `responseBody`.
- **Cron**: `{ expression }`. **Timer**: `{ interval }`.
- **Run JavaScript**: `{ value }`. A returned `null` is `{ "value": null }`; a script that returns nothing (`undefined`) gives `{}`, since the designer leaves the member out.
- **HTTP Endpoint**: the Native result keeps its members, so `RouteData`, `ParsedContent`, `Files` and `File` keep their
  paths, and gains `Request`, in the shape of the designer's `HttpRequestModel` without files:
  `{ path, method, headers, query, body, routeData }`. The kernel edge reads JSON and text bodies only, so there is no
  `form`; spec 1258 adds multipart content.

### D3. The request carries what the designer's request needs

The Native request gains two members, set by the HTTP edge:

- `EndpointPath`: the request path below the edge's base path, without leading or trailing slashes.
- `BodyText`: the body as the text the client sent, for a body the edge parsed as JSON. A text body is already its text.

`Request.path` is `EndpointPath` in lower case, as the designer normalizes it; a request without one (stored before this
change, or built by a test) reads the full path without its slashes. `Request.body` is the text, null without a body. A
text body is decoded with its declared charset; the designer decodes UTF-8, so the two agree for UTF-8 text. `Request.headers` and `Request.query` hold
each field as an array of one value. The kernel's HTTP rules stay: header names are lower case, credentials are left
out, and repeated fields are joined into one value. Those are values, not shapes; the shapes match.

### D4. Mapping

`NativeActivityShapes.cs`:

- Write HTTP Response: `StatusCode` → `statusCode`, `Headers` → `headers`, `Body` → `body`, `ContentType` →
  `contentType`, `$result` → the whole result.
- Send HTTP Request: `StatusCode` → `statusCode`, `ResponseBody` → `responseBody`, `ResponseHeaders` →
  `responseHeaders`, `$result`.
- Cron: `Result` → `expression`, `$result`. Timer: `Result` → `interval`, `$result`.
- Run JavaScript: `result` → `value`, `$result`.
- HTTP Endpoint: `Request` → `Request`, any member. `RouteData` and `ParsedContent` are unchanged.

A member read selects inside the designer's shape, by its designer name (`Request.headers`, `ResponseHeaders.Content-Type`).

## User Scenarios & Testing

### User Story 1 - Read a response a workflow writes (Priority: P1)

**Independent Test**: map a workflow whose Write HTTP Response is read, run it on the Native model, and compare the
output with the designer's serialized `HttpResponseInstruction`.

**Acceptance Scenarios**:

1. **Given** Write HTTP Response with status 201, header `X-Order: 42`, body `{ "id": 42 }` and no content type,
   **When** a later node reads its whole result, **Then** it reads
   `{ "statusCode": 201, "headers": { "X-Order": ["42"] }, "body": { "id": 42 }, "contentType": null }`.
2. **Given** the same node, **When** a later node reads `StatusCode`, `Headers`, `Body` and `ContentType`, **Then** each
   reads the matching member.

### User Story 2 - Read the whole result of Send HTTP Request, Cron, Timer and Run JavaScript (Priority: P1)

**Acceptance Scenarios**:

1. **Given** Send HTTP Request answered `200` with body `ok`, **When** its whole result is read, **Then** it is
   `{ "statusCode": 200, "responseBody": "ok", "responseHeaders": { ... } }`.
2. **Given** a Send HTTP Request that times out, **When** its whole result is read, **Then** each member is null.
3. **Given** a Cron start, a Timer start or a Run JavaScript, **When** its whole result is read, **Then** it is the
   designer's `{ "expression": ... }`, `{ "interval": ... }` or `{ "value": ... }`.

### User Story 3 - Read the request an HTTP Endpoint received (Priority: P1)

**Acceptance Scenarios**:

1. **Given** a `POST /workflows/orders/42?x=1` with a JSON body on endpoint `orders/{id}`, **When** the workflow reads
   `Request`, **Then** it reads `{ "path": "orders/42", "method": "POST", "headers": { "content-type": ["application/json"] },
   "query": { "x": ["1"] }, "body": "<the body as sent>", "routeData": { "id": "42" } }`.
2. **Given** the same request, **When** the workflow reads `Request.path`, `Request.body` or `Request.headers`, **Then**
   it reads that member.

### Edge Cases

- Run JavaScript returning `null`: the whole result is `{ "value": null }`; returning nothing gives `{}`. In both, `result` reads null.
- Write HTTP Response with status 0: the response and the result say 200.
- A request stored before this change has no `EndpointPath` or `BodyText`: `path` is its full path without slashes, and
  a JSON body reads as its compact JSON text.

## Requirements

- **FR-001**: Write HTTP Response's four outputs and whole result MUST be readable on the default host, in the designer's shape.
- **FR-002**: The whole result of Send HTTP Request, Cron, Timer and Run JavaScript MUST be readable, in the designer's shape.
- **FR-003**: HTTP Endpoint's `Request` and each of its members MUST be readable, in the designer's `HttpRequestModel` shape.
- **FR-004**: Reads that map today MUST keep returning the same values.
- **FR-005**: Native-authored workflows, which do not set `DesignerResult`, MUST read the Native results as before.
- **FR-006**: Unit tests MUST cover each read: the mapper's path and the value a run returns.

## Success Criteria

- **SC-001**: The reference's findings for these reads report no difference once it is generated on this code.
- **SC-002**: A workflow with each read publishes on the default host, and its run returns the designer's shape.

## Out of scope

- HTTP Endpoint `Files` and `File` (spec 1258), and the endpoint's whole result.
- HTTP Endpoint Authorize and Policy; activities the default host does not run.
- Carrying repeated header and query values apart, or header names as sent.
