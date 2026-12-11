# Tasks: HTTP Endpoint request handling on the kernel host

Spec: [spec.md](spec.md) · Plan: [plan.md](plan.md)

## Phase 1: model and mapping

- [x] T001 Native `HttpEndpoint` inputs, `HttpRequest.Files`/`File`, completion with `Files` and `File` (FR-008)
- [x] T002 `HttpRouteOptions` on `HttpRoute`; route table reads them, refuses Async waits and differing waits (FR-002)
- [x] T003 Mapper rules and results; drop the scoped test-run exception (FR-001)

## Phase 2: the edge

- [x] T004 Per-route deadline and body bound in `KernelHttpRequestHandler` (FR-003, FR-004)
- [x] T005 Async start through `SendAsync`, `202` answer (FR-005)
- [x] T006 Multipart reading and upload checks (FR-006, FR-007)

## Phase 3: tests and docs

- [x] T007 Unit tests for mapping, route table, edge answers and handler (FR-009)
- [x] T008 Kernel host README limits; un-skip the Elsa 3 form-files publish tests (#6664); the suspend-and-resume test stays skipped, because the kernel host holds a Sync start until the deadline when the workflow waits before it answers
