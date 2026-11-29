# Tasks: Provisional plain-JSON read of a completely captured value

**Input**: [spec.md](spec.md), [plan.md](plan.md)

## Phase 1: Foundation

- [x] T001 Add `ValueFormat` and its query parsing (unknown value → 400) in `Essentials/src/Workflows/Runtime/Api/Requests/ValueFormat.cs`
- [x] T002 Add `DiagnosticSnapshotPlainJson.TryConvert` in `Essentials/src/Workflows/Runtime/Api/Services/DiagnosticSnapshotPlainJson.cs`
- [x] T003 [P] xunit tests for T002: every node kind round-trips (number text, string/date text, member order, null vs absent, duplicate names, empties); every loss marker at root and nested two levels refuses (SC-001, SC-002)
- [x] T004 Add the `snapshotIncomplete` 409 signal and its problem rendering in `Api/Endpoints/RuntimeEndpointSignals.cs` and the activity-inspection problem renderer

## Phase 2: User Story 1 — value-evidence payload (P1)

- [x] T005 [US1] `format` on `GetActivityExecutionValuePayload`, `IActivityExecutionValuePayloadReader`, `ActivityExecutionValuePayloadReader` (outcome `Incomplete`, audit `unavailable`) and the endpoint; `Format` on `ActivityExecutionValuePayloadView`
- [x] T006 [US1] Tests: plain returns the value; incomplete → 409 `snapshotIncomplete` + audit `unavailable`; Payload-mode value unchanged; denied unchanged; default response unchanged

## Phase 3: User Story 2 — variable-write payload (P1)

- [x] T007 [US2] `format` on `GetVariableWritePayload` and `VariableLifecycleInspectionService.ReadPayloadAsync` (outcome `Incomplete`) and the endpoint; `Format` on `VariableWritePayloadView`
- [x] T008 [US2] Tests: written tree → plain; captured null → `null`; incomplete → 409; overwritten/refused unchanged

## Phase 4: User Story 3 — instance outputs (P2)

- [x] T009 [US3] `format` on `GetWorkflowInstance` and the endpoint; plain outputs in `WorkflowInstanceDetailsService`; `SnapshotIncomplete` on `WorkflowOutputView`
- [x] T010 [US3] Tests: plain output; incomplete output marked, others returned; redacted unchanged; default unchanged

## Phase 5: Polish

- [x] T011 No capability id (spec FR-009)
- [x] T012 Endpoint docs mention the option and that it is provisional (FR-010)
- [x] T013 Build and run the affected test projects; regenerate maps or catalogs if a check requires it
- [x] T014 Template diff for S-15 (plan, *Template change*); the suites run on a fresh Migration host is S-15's (SC-004)
- [ ] T015 Set spec Status to Implemented
