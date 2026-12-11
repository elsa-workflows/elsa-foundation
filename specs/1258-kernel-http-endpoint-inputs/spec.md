# Feature Specification: HTTP Endpoint request handling on the kernel host

**Feature Branch**: `agent/claude/kernel-http-endpoint-inputs`

**Created**: 2026-12-11

**Status**: Implemented — PR #6865

**Input**: Part of initiative #3052. On 2026-12-11 the owner decided that the workflow kernel is the source of truth:
an input Studio offers must work on the default host. The generated activity reference listed where Studio and the
kernel disagree. This specification covers the HTTP Endpoint inputs that the kernel host refuses at publish today,
except Authorize and Policy (#6856).

## Problem

Studio offers these HTTP Endpoint inputs. The default (kernel) host refuses each one at publish:

| Input | Refusal today |
|---|---|
| Request timeout | "this host's reply deadline is the route timeout" |
| Request size limit | "this host's HTTP edge sets the request size limit" |
| Response mode other than Sync | "this host answers a request from the workflow only" |
| File size limit, Allowed file extensions, Blocked file extensions, Allowed MIME types (spec 1247) | "this host's HTTP edge does not check uploaded files" |

The kernel HTTP edge also reads no uploaded files: it answers a `multipart/form-data` request with `415`, so the
endpoint's `Files` and `File` outputs have nothing to hold. Example: an endpoint `POST uploads` with File size limit
`1024` cannot be published on the default host, and an endpoint without limits cannot receive a file.

## Decisions

### D1. The inputs are the activity's, fixed at publish

The owner settled that these inputs belong to the activity, as Studio offers them. Each is a literal, fixed at publish,
as on the designer activity. The kernel mapper turns each into an input of the Native HTTP endpoint. The route table
reads them from the node, as it reads the release rule today, and the HTTP edge enforces them for each matched route.
An expression on any of them is refused, naming the input.

### D2. Request timeout bounds the reply deadline

The request timeout is a time span (`00:00:30`). A route's deadline is the shorter of the request timeout and the
host's route timeout. A zero or unset timeout leaves the host's route timeout. A request past its deadline is answered
as today (`408`, or the host's timeout handler). A negative or malformed value is refused at publish.

### D3. Request size limit bounds the body

The request size limit is a whole number of bytes, zero or more. A route reads at most the smaller of the limit and the
host's maximum request body. A larger body is answered `413`, as today. A negative value is refused at publish.

### D4. Response mode Async answers `202` once the start is admitted

Sync, the default, holds the request until the workflow answers, as today.

Async ("Accept and run in background") on a route that starts a workflow admits the start without holding the
request, and answers `202 Accepted` with no body and the run's `x-elsa-workflow-instance-id` header. The workflow runs
in the background; a response it writes goes to no caller. The answers when the start is not admitted follow the held
path: `429` or `503` with `Retry-After` under pressure, `404` when the route's publication changed meanwhile, `503`
otherwise.

Async on an endpoint that waits in the middle of a workflow is refused at publish, with the guidance to set the
response mode to Sync. A request that resumes a waiting workflow is delivered through the held request today; sending
it without a held caller needs a new kernel ingress path, which is a follow-up.

### D5. The edge reads uploads, then checks the limits

For a `multipart/form-data` body, within the size bound of D3:

- each file part becomes a file value of spec 1247 D1 (`name`, `fileName`, `contentType`, `length`, `content`), in
  request order. A part whose file name is empty is a form field. A file name keeps no directory part. A missing
  content type is `application/octet-stream`.
- each other part becomes a form field. The request's body is the object of the fields: one value as a string,
  several as an array, `{}` without fields. This is what `ParsedContent` reads on the designer activity (spec 1247 D5).
- a malformed body is answered `400`.

The edge then checks the endpoint's upload limits before it starts or resumes anything, in Elsa 3's order: size,
allowed extensions, blocked extensions, MIME types. A failure is answered `413` or `415` with
`{"message": "..."}` and the designer's messages. Extensions compare without case, with the dot, after trailing dots
and spaces are dropped from the file name. MIME types compare without case.

### D6. `Files` and `File` read as on the designer activity

The endpoint's result gains `Files` (the file values, `[]` without files) and `File` (the first file, or `null`).
The request a workflow receives carries its files once; the endpoint's result holds them as `Files` and the first
again as `File`, as the designer activity's result does. The `Request` output holds no files.

### D7. Waits on one route shape agree

Two waits may share one route shape today when they read alike. They must now also agree on these settings, as they
agree on the release rule; two that differ are refused at publish as a conflict, because the edge matches the shape
once.

## User Scenarios & Testing

### User Story 1 - Limits and timeout publish and apply (Priority: P1)

An author sets a request timeout and a request size limit on an endpoint and publishes it on the default host.

**Independent Test**: map an endpoint with the inputs set, build the route table, and drive the edge with a request.

**Acceptance Scenarios**:

1. **Given** Request timeout `00:00:01` and a host route timeout of 30 s, **When** a request starts the workflow,
   **Then** the reply deadline is 1 s.
2. **Given** Request size limit `10`, **When** an 11-byte body is posted, **Then** the answer is `413` and nothing starts.
3. **Given** a request timeout written as an expression, **When** it is published, **Then** it is refused naming the input.

### User Story 2 - Accept and run in background (Priority: P1)

**Acceptance Scenarios**:

1. **Given** a start route with Response mode Async, **When** a request arrives, **Then** the start is admitted, the
   answer is `202` with the instance header, and no reply is awaited.
2. **Given** Response mode Async on a mid-flow endpoint, **When** it is published, **Then** it is refused with the
   guidance to use Sync.

### User Story 3 - Uploads (Priority: P1)

**Acceptance Scenarios**:

1. **Given** an endpoint without limits, **When** two files and a field are posted as multipart, **Then** the
   workflow's `Files` holds both files in order, `File` the first, and `ParsedContent` the field.
2. **Given** File size limit `10`, **When** a 20-byte file is posted, **Then** the answer is `413` with
   `The maximum file size allowed is 10 bytes.` and nothing starts.
3. **Given** Allowed file extensions `.txt`, Blocked file extensions `.exe` or Allowed MIME types `text/plain`,
   **When** a file breaks the rule, **Then** the answer is `415` with the designer's message.
4. **Given** a malformed multipart body, **When** it is posted, **Then** the answer is `400`.

### Edge Cases

- An empty file: `length` 0, `content` `""`.
- `C:\x\a.txt` as the file name: `a.txt`.
- No files: `Files` is `[]`, `File` is `null`, and the stored request is unchanged.
- A request without a body on an endpoint with upload limits: no check applies.

## Requirements

- **FR-001**: The kernel mapper MUST map Request timeout, Request size limit, Response mode and the four upload limits
  to Native HTTP endpoint inputs, and refuse an expression or a value of the wrong form with the input named.
- **FR-002**: The route table MUST carry each route's settings, and refuse Async on a wait route and waits on one shape
  whose settings differ.
- **FR-003**: The edge MUST bound the reply deadline by the shorter of the request timeout and the host's route timeout.
- **FR-004**: The edge MUST bound the body by the smaller of the request size limit and the host's maximum.
- **FR-005**: The edge MUST admit an Async start without holding the request and answer `202` with the instance header.
- **FR-006**: The edge MUST read `multipart/form-data` into file values and form fields, and answer `400` for a
  malformed body.
- **FR-007**: The edge MUST check the upload limits in Elsa 3's order with the designer's status codes and messages,
  before it starts or resumes a workflow.
- **FR-008**: The HTTP endpoint's result MUST expose `Files` and `File` in the designer's shape.
- **FR-009**: Unit tests MUST cover each limit, each mode and each refusal answer.

## Success Criteria

- **SC-001**: None of the inputs above is refused at publish on the default host when set to a literal Studio offers,
  except Async on a mid-flow endpoint.
- **SC-002**: Unit tests prove each limit, each mode and each refusal answer.

## Out of scope

- Authorize and Policy (#6856).
- Async on an endpoint that waits in the middle of a workflow (D4): a follow-up issue.
- Form fields of an `application/x-www-form-urlencoded` body: the kernel edge keeps answering `415` for it.
- The width of the `Request` output: the readable results work owns it; it must keep files out of it (D6).
- ADR 0101 slice 7 (#6783) moves the HTTP edge into a module later; this work builds on today's edge.
