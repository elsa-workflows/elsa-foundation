# Tasks: Current variable values in a kernel run's inspection

**Input**: [spec.md](spec.md), [plan.md](plan.md)

## Phase 1: Foundation read

- [x] T001 Add `IActorCommittedStateReads` to `essentials/src/ActorFoundation/Contracts/Reads.cs`
- [x] T002 Implement it in `BuiltIn/Store/EntityFrameworkCore/GeneratedRootReads.cs`; forward from `BuiltIn/Sqlite/SqliteEmbeddedReads.cs` and `BuiltIn/PostgreSql/PostgresPreviewFoundation.cs`
- [x] T003 `KernelHost/KernelRuns.cs`: `ReadCommittedStateAsync`

## Phase 2: Kernel API

- [x] T004 [US1] `NativeExecutableMapper.NativeVariableName`
- [x] T005 [US1] `KernelApi/KernelRunVariables.cs`: the root frame from committed Native state
- [x] T006 [US1][US2] `WorkflowVariableView` and `WorkflowInstanceDetailsView.Variables` in `Api/Http/Models/WorkflowExecutionViews.cs`
- [x] T007 [US1][US2] `KernelWorkflowInstanceDetailsService` fills the variables under the redaction rule; register the reader

## Phase 3: Studio

- [x] T008 [US3] `WorkflowInstanceDetails.variables` type, `RunVariableValues`, tab visibility in `WorkflowInstances.tsx`
- [x] T009 [US3] Studio tests for the tab and the table

## Phase 4: Tests

- [x] T010 [US1][US2] Kernel tests: a suspended run and an ended run (real Native turns), no permission, sensitive declaration, reserved name, null vs none, no state
- [x] T014 [US1] Review round 1: a faulted run, an isolated Test Run and a timed-out read in the kernel tests; the SQLite `sqlite-root-actor-reads` check reads an ordinary root's committed state and nothing outside its scope
- [x] T011 Elsa 3 harness reads the frame from the details route; un-skip the three `#6664:` `RootVariableFrame` tests

## Phase 5: Docs and status

- [x] T012 `docs/architecture/foundation-contract.md`, `KernelApi/README.md` and `KernelApi/EXTENSION_POINTS.md`
- [x] T013 Spec status Implemented in the finishing PR
