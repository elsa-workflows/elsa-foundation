# Implementation Plan: Installed credential and background activities on the kernel host

**Branch**: `agent/claude/1263-kernel-installed-leaves` | **Date**: 2026-12-11 | **Spec**: [spec.md](spec.md)

## Summary

Two refusals of the kernel host's installed-activity path go: credential inputs and background placement. A credential
input's secret reference rides on the hosted node as a reference and is resolved by the host's installed-activity
runner at each activation, under the shell tenant the run's connections are applied to, then registered with the
secret mask. A hosted node runs as a background job when its node is placed in the background or its registration
declares background placement; the job runs the same `HostedActivity` through the host's runner.

## Technical Context

**Language/Version**: C# / .NET 10 (repository default)
**Projects touched**: `Elsa.Workflows.Runtime.Native.Activities` (hosted ref and call), `Elsa.Workflows.Runtime.Native.Model`
(node validation, background timeout and outcome, job context), `Elsa.Workflows.Runtime.KernelHost` (mapper,
`InstalledActivities`, `LegacyActivitySource`), `Elsa.Workflows.Runtime.KernelInProcessHosting` (scoped runner passes the
tenant).
**Testing**: xunit, `essentials/tests/Workflows/Runtime/KernelHost/Tests` and the Native model tests. No integration or
whole-host suites run locally (owner rule).

## Constitution Check

- No new dependency between packages: Native keeps no reference to the runtime core; its secret reference is its own
  record, mapped by the KernelHost mapper.
- No new extension point. Existing replacement contracts are consumed (`IRuntimeSecretResolver`, `IRuntimeSecretMask`).
- Not built on the Native twin model: no catalog entry, no twin, no per-activity mapper rule. ADR 0101 slice 3 later
  moves this behaviour into the engine's own leaf creation and deletes `HostedActivity` and `InstalledActivities`; the
  pieces here (reference-only secrets, per-activation resolution, descriptor-read background trait) carry over.

## Design

### Credential inputs

1. `Native.HostedActivityRef.Secrets`: input key → `NativeSecretReference(Name, TypeName, Scope)`; part of equality.
   `NativeHostedCall.Secrets` carries it to the host. `HostedActivity` passes it on, inline and in a job.
2. Mapper, hosted node: a `SecretRead` binding on an input whose pinned contract is a credential goes into `Secrets`
   and not into `Inputs`. Every other `SecretRead` is refused as today. `RequireHostedShape` drops the credential gap.
3. `InstalledActivities`: `InstalledActivityGap.CredentialInput` removed. After the plain inputs are set, each secret is
   resolved: no resolver or no mask → `hosted.secret-unavailable`; no tenant for this run → `hosted.secret-not-admitted`;
   a failed resolution → `hosted.secret-unresolved` naming the input and the resolver's failure code. A key that is no
   credential input of the type faults `hosted.input-unknown`-style before anything is resolved. The value is registered
   with the mask under the invocation and set through the input's own conversion.
4. `ScopedInstalledActivities` passes the shell tenant from `ConnectionTenantFor(call.Tenant)` as the secret tenant.

### Background placement

5. `Native.HostedActivityRef.Background`: `NativeBackgroundPlacement(TimeoutInput, DefaultTimeoutMilliseconds,
   TimeoutOutcome)`, or null. `Workflow` validation sets `node.Background` for it. The timeout input and timeout
   outcome are read through one helper for a class attribute or a hosted placement.
6. Mapper: placement from the registration's descriptor (`BackgroundPlacement`), else an empty placement when the
   node's `ExecutionPlacement` is Background. `RequireHostedShape` drops the placement refusal.
7. `LegacyActivitySource` reads `Elsa.Activities.BackgroundAttribute` into the descriptor.
8. `NativeExecutionModel.ExecuteBackground` gives the job's `ActivityContext` the host's runner and the job's tenant.

### Docs

9. `docs/architecture/definitions-on-the-kernel.md` (the KernelHost README points there): secrets on credential inputs of installed
   activities, background installed activities.

## Tests

- Mapper: credential `SecretRead` lands in `Secrets` and not in `Inputs`; `SecretRead` elsewhere refused; background
  placement from node and from descriptor; credential and background refusals gone; structure refusal kept.
- Runner: secret resolved under the tenant and set; fault masked; three failure codes; no tenant → not resolved.
- Native: a hosted background node starts a job whose arguments hold no secret; the job runs through the host runner;
  timeout outcome and deadline from the hosted placement.
