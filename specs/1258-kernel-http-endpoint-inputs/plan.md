# Implementation Plan: HTTP Endpoint request handling on the kernel host

**Spec**: [spec.md](spec.md) · **Branch**: `agent/claude/kernel-http-endpoint-inputs`

## Summary

The mapper turns the endpoint's literal settings into Native HTTP endpoint inputs. The route table reads them into
each route's options. The HTTP edge applies them: a shorter deadline, a smaller body bound, an Async start without a
held caller, multipart reading, and the upload checks. The Native endpoint completes with `Files` and `File`.

## Constitution and constraints

- No new module, feature or project reference. The upload check is a few lines duplicated from the designer's
  `HttpEndpointUploadLimits`: `essentials` cannot reference `extensions/Http` (duplication over dependency).
- Tests are xunit only. No local integration or whole-host test runs; the touched unit test projects only.
- Pre-stable: a stored request without files is unchanged; the endpoint's result gains `Files` (`[]`).

## Design

### 1. Mapper rules (`KernelHost/NativeActivityShapes.cs`)

`InputRule.Literal` gains `NullIsUnset`: a literal null binds nothing. The seven `Unmodelled` rules become `Literal`
rules:

| Studio input | Native input | Form |
|---|---|---|
| `RequestTimeout` | `RequestTimeout` | milliseconds, from the `c` time span form; 0 or more |
| `RequestSizeLimit` | `RequestSizeLimit` | whole bytes, 0 or more |
| `ResponseMode` | `RespondAsync` | `Sync`/`1` is false, `Async`/`0` is true |
| `FileSizeLimit` | `FileSizeLimit` | whole bytes, 0 or more |
| `AllowedFileExtensions`, `BlockedFileExtensions`, `AllowedMimeTypes` | same names | array of strings, blanks dropped |

Results: `Files` → `Files`, `File` → `File`. The scoped test-run exception in `NativeExecutableMapper` for these keys
goes: a literal now maps on every transport.

### 2. Native model (`Native/Model/Activities.cs`, `HttpRoutes.cs`)

- `HttpEndpoint` gains the inputs above (edge settings; they do not change what the activity does) and completes with
  `Files` (`[]` when none) and `File`.
- `HttpRequest` gains `Files` and `File` (`JsonArray?`, `JsonObject?`), left off the wire when null.
- `HttpRoute` gains `Options` (`HttpRouteOptions`: timeout, size limit, async, upload limits), read from the node's
  literal inputs. `HttpRoutes` refuses Async on a wait route and waits on one shape whose options differ.

### 3. Edge (`KernelHost/KernelHttpEdge.cs`, `KernelHosting/KernelHttpRequestHandler.cs`, `KernelInProcessHosting/KernelHttpRequestFields.cs`)

- `KernelHttpEdge.CheckUploads(options, files)`: the designer's order, codes and messages; `KernelHttpEdge.Accepted(admission)`:
  the answer to an Async start's admission.
- `KernelHttpRequestFields.ReadMultipartAsync`: file values and fields from a bounded body, or null when malformed.
- `KernelHttpRequestHandler`: per-route deadline and body bound; multipart branch; upload check; Async start through
  `IIngress.SendAsync`.

## Tests

- `MappingStructureTests`/`MappingRefusalTests`: each rule maps, refuses an expression and a bad value; results map.
- Route table: options read, Async wait refused, differing waits refused.
- `KernelHttpEdge`: each upload rule and message; Async admission answers.
- Handler with a fake ingress over `DefaultHttpContext`: deadline, size limit, Async `202`, multipart files and fields,
  `400`, `413`, `415`.
- Native endpoint: completes with `Files` and `File`.
