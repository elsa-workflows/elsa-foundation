# Tasks: Activity results a workflow reads on the kernel host

Spec: [spec.md](spec.md) · Plan: [plan.md](plan.md)

## Phase 1: Native results

- [x] T001 `DesignerResult` on `RunJavaScript`, `Timer`, `Cron` with the designer shapes (FR-002, FR-005)
- [x] T002 `SendHttpRequest` designer shape, null members without a response (FR-002)
- [x] T003 `WriteHttpResponse` `DesignerResult`: designer shape, status below 1 sends 200 (FR-001)
- [x] T004 `HttpRequest.EndpointPath`/`BodyText`; `HttpEndpoint` `DesignerResult` adds `Request` (FR-003)

## Phase 2: edge and mapper

- [x] T005 Edge sets `EndpointPath` and `BodyText` (handler and standalone waits) (FR-003)
- [x] T006 Mapper: bind `DesignerResult`, map the reads (FR-001..FR-004)

## Phase 3: tests and docs

- [x] T007 Unit tests: mapper paths and run values for each read (FR-006)
- [x] T008 Kernel host README and remarks; spec status
