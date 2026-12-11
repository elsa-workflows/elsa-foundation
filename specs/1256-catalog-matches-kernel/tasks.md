# Tasks: Studio's catalog matches what the kernel runs

**Input**: [spec.md](spec.md), [plan.md](plan.md)

## Phase 1: Send HTTP Request (US1)

- [x] T001 [US1] Add `HttpActivityOutcomes.ResponseTooLarge` and declare it on `SendHttpRequest` (FR-001)
- [x] T002 [US1] Declare `DefaultValue = "00:01:00"` on `SendHttpRequest.Timeout` (FR-002)
- [x] T003 [US1] Scanner tests: outcome listed, Timeout default 60 s

## Phase 2: HTTP Endpoint (US2)

- [x] T004 [US2] Scanner reads a JSON array default for a collection input (FR-004), with a fixture test
- [x] T005 [US2] Declare defaults on `CanStartWorkflow` (false) and `SupportedMethods` (["GET"]) (FR-003, FR-004)
- [x] T006 [US2] Scanner tests for both defaults; kernel mapping test that a node bound to these defaults maps as an empty one (FR-010)

## Phase 3: Switch (US3)

- [x] T007 [US3] Add `ActivityCaseOutcomesAttribute`; declare it on `Switch`
- [x] T008 [US3] Scanner writes `dynamicOutcomes` kind `labelPerCase` (FR-005, FR-006), with tests

## Phase 4: For Each on the kernel (US4)

- [x] T009 [US4] Native `ForEach.ExposeIndex`; hide the index, keep the iteration in the tag; `PrepareRetry` accepts both shapes (FR-007, FR-008)
- [x] T010 [US4] Drop the `Unmodelled` rule in `NativeActivityShapes`
- [x] T011 [US4] Mapper: a hiding loop no longer shadows outer reads (FR-009); update the mapping tests
- [x] T012 [US4] Kernel turn tests: index hidden and shown; iterations distinct

## Phase 5: Polish

- [x] T013 Regenerate the contract-surface baseline
- [x] T014 Run the reference generator on the branch and check the findings (SC-001)
- [x] T015 Set Status: Implemented
