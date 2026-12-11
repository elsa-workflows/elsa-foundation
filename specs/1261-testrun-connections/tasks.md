# Tasks: Test Runs use the host's connections

**Input**: [spec.md](spec.md), [plan.md](plan.md)

## Phase 1: User Stories 1 and 2 (P1)

- [x] T001 [US1][US2] `AppliesConnections` (now `ConnectionTenant`) takes the shell's Test Run namespace and accepts it besides the shell's tenant
  in `essentials/src/Workflows/Runtime/KernelInProcessHosting/KernelShellRuntime.cs`
- [x] T002 [US1] `ScopedInstalledActivities` passes the Test Run namespace on (same file)
- [x] T003 [US1][US2] `ApplyHttpConnectionAsync` and `ScopedInstalledActivities` ask `ConnectionTenantFor`, and the HTTP job resolves under the shell's tenant (same file)
- [x] T004 [US1][US2] Unit tests in `essentials/tests/Workflows/Runtime/KernelHost/Tests/InstalledActivityTests.cs`: the
  shell's tenant and its Test Run namespace apply; another tenant, another shell's namespace, a case variant, null, and
  any namespace when the shell takes no Test Runs do not
- [x] T005 Mutation-check each guard in T001/T003 (remove the clause, see a test fail, restore)

## Phase 2: Polish

- [x] T006 Refusal wording and comments stop saying a Test Run gets no connection: `InstalledActivities.cs`,
  `WorkflowConnectionAdmission.cs`, `HttpConnectionApplicator.cs`
- [x] T007 Docs: `docs/architecture/definitions-on-the-kernel.md`
- [x] T008 Catalogs: `essentials/src/Workflows/Runtime/KernelHost/EXTENSION_POINTS.md`,
  `extensions/Connections/src/Workflows/EXTENSION_POINTS.md`
- [x] T009 Build the touched projects; run the changed test class once (filtered)
- [x] T010 Spec status Implemented in the finishing PR

## Dependencies

T001 → T002, T003 → T004 → T005. T006–T008 independent. T009 after all code. T010 last.
