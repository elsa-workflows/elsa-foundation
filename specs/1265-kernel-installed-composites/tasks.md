# Tasks: Installed activities with child activities on the kernel host

**Input**: [spec.md](spec.md), [plan.md](plan.md)

## Phase 1: Native model

- [x] T001 Add `HostedComposite`, `INativeHostedComposites`, `NativeHostedComposite`, `NativeChildActivation` in `essentials/src/Workflows/Runtime/Native/Model/HostedComposite.cs`
- [x] T002 Add `Node.Structure`, hosted-composite validation and `Hydrator` creation in `Native/Model/Authoring.cs`; structure in `RecoveryMaterial.cs`
- [x] T003 Add `NativeExecutionOptions.HostedComposites`, the context members and the hosted iteration probe in `Native/Model/NativeModel.cs`

## Phase 2: Kernel host

- [x] T004 [US1][US3] Mapper: `TypeOf`, `MapNode` shape checks, `Hosted` and `Structure`, children per slot in `KernelHost/NativeExecutableMapper.cs`
- [x] T005 [US1] `KernelActivityRegistry`: composites available
- [x] T006 [US1][US2] `KernelHost/InstalledComposites.cs`: create, bind, adapt, state versions, faults
- [x] T007 [US1] Wire the option in `KernelInProcessHosting/KernelShellRuntime.cs` and register the runner
- [x] T008 [US3] `InstalledActivities`: the old-core structure refusal names the contract way

## Phase 3: Tests

- [x] T009 [US1] Composite runs its children and completes; state, inputs, structure, result, iteration paths
- [x] T010 [US2] Child fault, overridden fault, thrown callback, Fault, run cancellation, child cancel, stall
- [x] T011 [US3] Unknown slot, mismatched structure, credential/connection/background, old-core and leaf refusals kept

## Phase 4: Docs and status

- [x] T012 Update `docs/architecture/definitions-on-the-kernel.md` and `KernelHost/EXTENSION_POINTS.md`
- [ ] T013 Spec status Implemented in the finishing PR
