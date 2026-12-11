# Implementation Plan: Test Runs use the host's connections

**Branch**: `agent/claude/1261-testrun-connections` | **Date**: 2026-12-11 | **Spec**: [spec.md](spec.md)

## Summary

The shell decides in one place whether a run gets its tenant's connections: `KernelShellRuntime.AppliesConnections`
for installed activities (through `ScopedInstalledActivities`) and the tenant check at the top of
`KernelShellRuntime.ApplyHttpConnectionAsync` for the native Send HTTP Request job. Both compare the admitted actor
scope with the shell's tenant only. Both will also accept the shell's own Test Run namespace, the `BoundScope` the
hosting feature already derives with `EmbeddedTenant.Isolate(tenant, "workflow-test-run")` and passes to the runtime as
`testTenant`. `WorkflowConnectionAdmission` and `HttpConnectionApplicator` keep refusing for any other scope.

## Technical Context

**Language/Version**: C# / .NET (repo default)
**Primary Dependencies**: none new
**Testing**: xunit, `essentials/tests/Workflows/Runtime/KernelHost/Tests` (`InstalledActivityTests`)
**Target Platform**: default kernel host (`Elsa.Workflows.Runtime.KernelInProcessHosting`)
**Constraints**: no change to Test Run actor isolation, expiry or ingress; no ADR change (ADR 0097 holds: the Test Run
namespace is the shell tenant's); no Studio change.

## Constitution Check

- Scope narrow: two checks in one class, their comments, the refusal wording that named Test Runs, docs and catalogs.
- Tests: unit tests for the decision (one per accepted and refused scope), each guard mutation-checked.
- Extension-point catalogs updated where they describe the admission (`essentials/src/Workflows/Runtime/KernelHost`,
  `extensions/Connections/src/Workflows`).
- No new extension point, feature or package.

## Design

1. `ConnectionTenant(string? admitted, string tenant, string? testTenant)` replaces `AppliesConnections`: the shell's `tenant` when `admitted` equals it, or
   equals `testTenant` when that is not null; otherwise null. Ordinal comparison; a null `admitted` gets none. Both paths
   below use it, so the HTTP job resolves under the tenant it returns.
2. `ScopedInstalledActivities` takes the runtime's `ConnectionTenantFor` (step 3) instead of the bare tenant.
3. `ConnectionTenantFor(admitted)` on the runtime applies `ConnectionTenant` with the shell's tenant and Test Run
   namespace. `ScopedInstalledActivities` and `ApplyHttpConnectionAsync` both ask it; the HTTP job resolves the
   connection under the tenant it returns (the shell's), because the Test Run namespace holds no connections.
4. Refusal texts in `InstalledActivities` and `HttpConnectionApplicator` stop naming Test Runs ("runs of another tenant").
   A parallel change may rewrite these messages; on conflict keep its wording, minus any claim that a Test Run gets no
   connection.

## Project Structure

```text
essentials/src/Workflows/Runtime/KernelInProcessHosting/KernelShellRuntime.cs   # decision + HTTP job check
essentials/src/Workflows/Runtime/KernelHost/InstalledActivities.cs              # refusal wording, comments
essentials/src/Workflows/Runtime/Core/Models/WorkflowConnectionAdmission.cs     # doc comment
extensions/Connections/src/Workflows/Services/HttpConnectionApplicator.cs       # refusal wording, comment
essentials/tests/Workflows/Runtime/KernelHost/Tests/InstalledActivityTests.cs   # decision tests
docs/architecture/definitions-on-the-kernel.md
essentials/src/Workflows/Runtime/KernelHost/EXTENSION_POINTS.md
extensions/Connections/src/Workflows/EXTENSION_POINTS.md
```

## Complexity Tracking

None.
