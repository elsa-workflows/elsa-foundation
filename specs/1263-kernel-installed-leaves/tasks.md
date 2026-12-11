# Tasks: Installed credential and background activities on the kernel host

**Input**: [spec.md](spec.md), [plan.md](plan.md)

## Phase 1: Native model

- [ ] T001 Add `NativeSecretReference`, `NativeBackgroundPlacement`, `HostedActivityRef.Secrets` and `.Background`, `NativeHostedCall.Secrets` in `essentials/src/Workflows/Runtime/Native/Activities/Authoring.cs`; `HostedActivity` passes secrets on
- [ ] T002 Set `node.Background` for a hosted placement and read timeout input and outcome through one helper in `Native/Model/Authoring.cs` and `Native/Model/NativeModel.cs`
- [ ] T003 Give a background job's context the host runner and the job tenant in `Native/Model/NativeExecutionModel.cs`

## Phase 2: Kernel host (US1 credential, US2 background)

- [ ] T004 [US1] Mapper: credential `SecretRead` into `HostedActivityRef.Secrets`; drop credential and placement refusals in `KernelHost/NativeExecutableMapper.cs`
- [ ] T005 [US2] Mapper: background placement from the descriptor or the node placement
- [ ] T006 [US1] `InstalledActivities`: remove the credential gap; resolve, mask and set secrets; three fault codes
- [ ] T007 [US2] `LegacyActivitySource`: read `[Background]` into the descriptor
- [ ] T008 [US1] `KernelShellRuntime.ScopedInstalledActivities`: pass the secret tenant

## Phase 3: Tests

- [ ] T009 [US1] Runner tests: resolution, tenant, masking, failure codes (`InstalledActivityTests.cs`)
- [ ] T010 [US1][US2] Mapper tests: secrets and placement, refusals gone, structure refusal kept
- [ ] T011 [US2] Native tests: hosted background job, no secret in arguments, timeout outcome and deadline

## Phase 4: Docs and status

- [ ] T012 Update `docs/architecture/definitions-on-the-kernel.md` and `KernelHost/README.md`
- [ ] T013 Spec status Implemented in the finishing PR
