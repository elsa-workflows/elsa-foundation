# Tasks: Send HTTP Request parity

**Spec**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md)

## Phase 1 — Elsa 4 runtime

- [x] T001 `SendHttpRequest.RequestHeaders` → `IDictionary<string,string[]>?` with `HttpHeaderValuesJsonConverter`; add each header with all its values (FR-001)
- [x] T002 `AddContent` sends a body when `Content` is not null (FR-008)
- [x] T003 Activity tests for T001/T002 in `extensions/Http/tests`

## Phase 2 — Part 1: headers and authorization

- [x] T004 Rename `HttpResponseHeaders` contract to `HttpHeaderMap`; use it for `RequestHeaders`; drop `SingleHeaderValue` (FR-002, FR-003)
- [x] T005 Extract `Elsa3JavaScriptBodies.TryReturningBody` from the Switch rewrite and use it there
- [x] T006 Authorization step: fold JavaScript, refuse literal/other shapes, warnings (FR-004 … FR-007); `DisableAuthorizationHeaderValidation` read by it only
- [x] T007 New code `ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`; reworded `HttpAuthorizationUseConnection`

## Phase 3 — Part 2: request body

- [x] T008 `HttpRequestContent`: literal empty converts; String/Liquid carried; JSON wrap for JavaScript; Object → literal JSON; refusal lines (FR-009 … FR-013)

## Phase 4 — Part 3: response reading and warnings

- [x] T009 `ParsedContent` capture → `ResponseBody`; the member pass decides by the workflow variable's type; `TryGetArgument` emits the conversion (FR-014 … FR-016)
- [x] T010 New code `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-JSON`
- [x] T011 `Result` guidance (FR-017)
- [x] T012 Narrow `HttpOutcomeSingle` to non-flow nodes with a Flowchart `Done` connection (FR-018)

## Phase 5 — Registration, docs, tests

- [x] T013 Code table, coverage test, spec 236 contract, Mapping README (FR-019)
- [x] T014 `Elsa3SendHttpRequestParityTests` (mapping) and updates to existing expectations
- [x] T015 Import integration tests (publish + run) for each converted shape (SC-006)
- [x] T016 Regenerate migration fixtures; run scoped suites (Elsa3 Mapping, Migration, Import Integration, Http activities)
- [x] T017 Spec Status → Implemented; README/docs; file follow-ups as needs-triage sub-issues of #3052

## Follow-ups (needs-triage sub-issues of #3052)

- #6339 Native preview host SendHttpRequest differs (header arrays, Authorization, empty Content)
- #6340 Studio: a cleared Content must stay unset
- #6341 Map a non-flow request's Done connection onto Failed and Timeout
- #6342 Migration code table misses the bulk-dispatch codes
- #6343 WriteHttpResponse headers from a script or template returning JSON text
- #6344 Elsa 4 SendHttpRequest faults on a transport failure (required StatusCode projection)
