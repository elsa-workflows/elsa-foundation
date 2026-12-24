# Tasks: An honest refusal when a run is not admitted to the host's connections

Spec: [spec.md](spec.md) · Plan: [plan.md](plan.md)

## Phase 1: one code and message

- [x] T001 `WorkflowConnectionAdmission.NotAdmittedCode` and `NotAdmittedMessage`; `ConnectionFaultCodes.NotAdmitted` (FR-001, FR-002)
- [x] T002 `InstalledActivities`: the bound-input fault uses them (FR-001, FR-002)
- [x] T003 `HttpConnectionApplicator`: the closed-admission throw uses them (FR-001, FR-002, FR-004)
- [x] T004 `InstalledActivities`: a classified exception with the code becomes the step fault, masked (FR-003)

## Phase 2: tests, docs, wrap-up

- [x] T005 Tests: the code and message on both paths, the thrown-code path, other exceptions unchanged, the connector
      keeps the code (SC-001 to SC-003); mutation-check each guard
- [x] T006 Docs and extension-point catalogs
- [x] T007 Build the touched projects and run the changed test classes; review rounds until clean; set the status
