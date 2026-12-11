# Implementation Plan: Activity results a workflow reads on the kernel host

Spec: [spec.md](spec.md)

## Summary

Six Native activities complete with the designer's result shape when their `DesignerResult` input is on; the kernel
mapper binds that input on every published node and maps each read to the designer's member names. The Native HTTP
request gains the endpoint-relative path and the body text the designer's request holds.

## Technical context

- .NET, `System.Text.Json` nodes. Projects: `Elsa.Workflows.Runtime.Native.Model` (`HttpRequest`, `HttpEndpoint`,
  `WriteHttpResponse`), `Elsa.Workflows.Runtime.Native.Activities` (`RunJavaScript`, `Timer`, `Cron`, `SendHttpRequest`),
  `Elsa.Workflows.Runtime.KernelHost` (mapper), `Elsa.Workflows.Runtime.KernelHosting` and
  `Elsa.Workflows.Runtime.KernelInProcessHosting` (the HTTP edge).
- Tests: `essentials/tests/Workflows/Runtime/KernelHost/Tests`, xunit only. Runs use `NativeTurn` (one Native turn, no
  foundation). No integration or whole-host runs locally.
- Pre-stable: a stored result or request in the old shape is not migrated; a request without the new members still reads.

## Constitution check

- Duplication over dependency: the designer shapes are rebuilt as JSON in the Native activities; Native takes no
  reference to the designer's HTTP or scripting packages. Tests compare against the designer types' own serialization.
- No new extension point, feature or service registration.

## Design

### 1. Native activities (`DesignerResult`)

A shared helper `DesignerResults` (Native.Activities) builds each shape:

| Activity | Designer shape |
|---|---|
| `RunJavaScript` | `{ "value": v }`; `{}` when the script returns nothing (`NativeScriptResult.Returned` tells a returned `null` apart) |
| `Timer` / `Cron` | `{ "interval": s }` / `{ "expression": s }` |
| `SendHttpRequest` | `{ "statusCode", "responseBody", "responseHeaders" }`; all null without a response |
| `WriteHttpResponse` | `{ "statusCode", "headers", "body", "contentType" }` |
| `HttpEndpoint` | Native request members plus `"Request"`: `{ path, method, headers, query, body, routeData }` |

`WriteHttpResponse` and `HttpEndpoint` live in the Model project, so their part of the helper (`DesignerHttpResults`)
lives there; the Model project references the Activities project.

### 2. Native request

`HttpRequest.EndpointPath` and `HttpRequest.BodyText` (`string?`, left off the wire when null). Set in
`KernelHttpRequestHandler.AnswerAsync` (path below `basePath`, body text when parsed as JSON) and in
`KernelStandaloneHttpWaits.Read` (the saved relative path, the saved body text).

### 3. Mapper

`NativeActivityShapes.cs`: `AbsentDefaults` binds `DesignerResult` to true on the six activities; `Results` as spec D4.
The remarks drop the HTTP Endpoint request limit.

## Testing

- Mapper: each read maps to its path; `DesignerResult` is bound (`MappingStructureTests`, `MappingBindingTests`).
- Runs: map and run on `NativeTurn`; compare the output with the designer type serialized by `JsonConversionContract`
  (Write HTTP Response, Run JavaScript, Cron, Timer), and run Send HTTP Request's job with a fake client.
- HTTP Endpoint: start with a request carrying `EndpointPath` and `BodyText`; read `Request` and members.
- Edge: `KernelHttpRequestHandler` sets `EndpointPath` and `BodyText` (fake ingress over `DefaultHttpContext`), if a
  handler test seam exists; otherwise the standalone wait's model.
- Update the refusal test that expects `Request` members to be refused.
