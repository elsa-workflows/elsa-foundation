# HTTP workflow authoring

Use this guide for published Native and Flowchart endpoints served by Actor Foundation.

In Studio, create a workflow and choose **HTTP request and response** as its starting point. It contains a `POST /hello` endpoint connected to a JSON response. Change the route or response body in the inspector if needed, then publish. **Test HTTP request** calls the published endpoint and shows its actual status, content type and body. It executes a real workflow, so use appropriate test data.

The test dialog reads the workflow HTTP mount from the active server's API capability. It includes any shell or tenant path prefix and does not assume `/workflows/http`. Edit the endpoint route beneath that mount; the dialog does not let you change the server's base path. If the server does not advertise a usable workflow HTTP mount, Studio disables the request rather than guessing one. An unusable host mount is omitted with a server warning; other API capabilities remain available. Hosts must configure `HttpEndpointOptions.BasePath` as a decoded path without percent escapes, so the advertised mount matches ASP.NET's decoded request path.

With **Wait for workflow response** (`Sync`, the default), a reachable Write HTTP Response
supplies the response to the original exchange. A workflow that finishes without a response returns `204`.
A route with no published owner or waiter returns `404`.
A workflow that waits (for example at a mid-flow HTTP Endpoint) before it writes a response keeps the original request
open: the request gets the first response the workflow writes before the [request deadline](#synchronous-request-deadline),
and `408` when there is none by then. The workflow itself keeps waiting and resumes as usual. For a start that should return at once, choose
**Accept and run in background**. An imported Elsa 3 endpoint is `Sync`, and Elsa 3 answered such a request when the
workflow suspended; set the response mode to `Async` after import if callers rely on that.

With **Accept and run in background** (`Async`), a request that starts a workflow is answered `202 Accepted`
once the start is admitted, with the run's `x-elsa-workflow-instance-id` header and no body. The workflow then
runs on its own, and a response it writes goes to no caller. Publication refuses `Async` on an endpoint that
waits in the middle of a workflow.

Bind a request output when a later activity reads it. The Actor HTTP edge reads JSON, supported text and
`multipart/form-data` bodies and captures the decoded template values. For a multipart body, `ParsedContent`
holds the form fields, `Request.form` holds each field as a list of its values when the form has fields, and `Files`
and `File` hold the uploaded files (spec 1247). `Request.files` is never filled and is not offered to pick. A draft
with an input that picks it from the `Request` output has a validation error and cannot become a version, so it is
never published. Read `Files`. An endpoint accepts every HTTP method you select, and GET when you select none.
Two endpoints that start a workflow can share a path when they have no method in common.

**Request timeout** shortens the route's deadline below the synchronous request timeout; it cannot lengthen it.
**Request size limit** lowers the largest body the route reads below `HttpEndpointOptions.MaxRequestBodyBytes`;
a larger body returns `413`. A request is also refused `413` when, as the workflow receives it, it is over 15 MiB;
uploaded files count a third larger, as they are held in Base64. The upload limits (**File size limit**, **Allowed file extensions**, **Blocked file
extensions** and **Allowed MIME types**) are checked before the workflow starts or resumes, and a failed check
returns `413` or `415` with a JSON `message`. Each of these settings is a literal; publication refuses an expression.
Publication refuses enabled `Authorize` and a configured `Policy`.
Use a [standalone HTTP resource](../standalone-triggers.md) for authenticated source access.

## Synchronous request deadline

`KernelActivitiesHttp` exposes the shell-wide **Synchronous request timeout**
(`HttpEndpointOptions.SyncRequestTimeout`), which defaults to 30 seconds. After matching the route, the
Actor edge applies this deadline to reading the body, waiting for the Actor reply, and writing the response.
The timeout handler returns `408 Request Timeout` by default when the request deadline expires before
anything has been written. If the deadline interrupts an already-started response, the host aborts the exchange.

Studio's test-request dialog has a 35-second client timeout. Use another HTTP client if you configure
a longer server deadline and need to observe the full interval.

The [classic HTTP compatibility guide](../contributing/workbench-compatibility-tests.md#classic-executable-import-and-http-response-replay)
points to the pinned source for the earlier async response modes and durable endpoint bookmarks.
