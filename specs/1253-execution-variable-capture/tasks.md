# Tasks — Execution variable value capture

## Setup and foundations

- [x] T001 Verify the approved scope in specs/1253-execution-variable-capture/spec.md and claim #6647.
- [x] T002 Add the protected checkpoint sidecar and compatible shipped-store installation in essentials/src/ActorFoundation/BuiltIn/Store/EntityFrameworkCore.

## Story 1

- [x] T003 [US1] Carry the opt-in from VariableDefinition through essentials/src/Workflows/Publishing/Elsa.Workflows.Publishing and the kernel executable mapper.
- [x] T004 [US1] Record resolved committed writes and apply the host policy in essentials/src/Workflows/Runtime/Native/Model.
- [x] T005 [US1] Expose tenant-scoped metadata and audited payload reads in essentials/src/Workflows/Runtime/KernelApi.
- [x] T006 [US1] Prove publishing, exact values, restart, commit atomicity, authorization and audit via the composed host fixture.

## Story 2

- [x] T007 [US2] Implement quota omission, null distinction, expiry and authorized erasure in the actor store and KernelApi.
- [x] T008 [US2] Prove each disposition independently on the composed host.

## Story 3

- [x] T009 [US3] Prove retained terminal output with capture disabled through essentials/tests/ActorFoundation/Native/Run/WorkbenchTerminalOutputs.cs.

## Delivery

- [ ] T010 Run targeted and architecture checks and record independent exact-head review, required CI, and resulting-main acceptance.
