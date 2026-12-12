# Implementation Plan: Current variable values in a kernel run's inspection

**Branch**: `agent/claude/6875-kernel-run-variables` | **Date**: 2026-12-11 | **Spec**: [spec.md](spec.md)

## Summary

The engine already keeps each workflow variable's current value in the run's committed Native state
(`NativeState.Variables`). This plan reads that state through a new optional foundation read, projects the declared
workflow variables from it in the kernel API, puts them on the instance details view under the outputs' redaction rule,
and shows them in Studio's Variables tab. The Elsa 3 import harness reads them over HTTP, so the three skipped tests run
against the real route.

## Technical Context

- **Language**: C# / .NET 10 (server), TypeScript / React (Studio client).
- **Projects touched**: `ActorFoundation/Contracts`, `ActorFoundation/BuiltIn/{Store/EntityFrameworkCore,Sqlite,PostgreSql}`,
  `Workflows/Runtime/{KernelHost,KernelApi,Api/Http}`, Studio `Elsa.Studio.Workflows/Client`, Elsa 3 import integration tests.
- **Testing**: new unit tests are xunit, in `Elsa.Workflows.Runtime.KernelHost.Tests`, and Studio vitest. The SQLite
  provider read gets a case in the existing `sqlite-root-actor-reads` check of the `Elsa.ActorFoundation.Native.Run`
  check runner. The Elsa 3 import integration tests run in CI only (no local whole-host runs).

## Constitution Check

- Duplication over dependency: the kernel API keeps its own projection; no new package reference.
- Internal by default: every new type is `internal` except the optional foundation contract and the view record.
- Extension points: `IActorCommittedStateReads` is a new optional foundation read, implemented by the two shipped
  providers; `docs/architecture/foundation-contract.md` lists it.
- Risk-based tests: the projection (presence, null, reserved names, redaction, sensitive policy) and the details
  service (suspended and ended runs, no state, no permission) are tested; the SQLite provider read is checked
  in the `sqlite-root-actor-reads` check runner case, and end to end by the Elsa 3 import tests in CI.

## Design

1. **Foundation read (D3).** `Kernel.Foundation.Contracts.IActorCommittedStateReads` with
   `ReadCommittedStateAsync(BoundScope, ActorRef)` returning the existing `CommittedActorCheckpoint(State, Status,
   Parked)`. `GeneratedRootReads` implements it: an isolated scope reads only an isolated Test Run root (as
   `ICommittedRootStateReads` does); an ordinary scope reads the ordinary root (as the user-task read does). The SQLite
   reads and the PostgreSQL foundation forward to it.
2. **KernelRuns.** `ReadCommittedStateAsync(ActorRef)` asks the foundation's reads when they implement the contract,
   else answers null.
3. **Native name.** `NativeExecutableMapper.NativeVariableName(name)` exposes the mapper's rule for variables kept under
   another name (#6797), so the read side finds `input`, `output` and the loop names.
4. **Projection.** `KernelRunVariables.ReadAsync(run)` (KernelApi): reads the committed state of the run (through the
   run's own reads, so a Test Run uses the isolated namespace), parses only `Variables`, and builds a root
   `VariableFrameState` keyed by variable key: a present value inline, JSON `null` as explicit null, a missing name as
   absent, each with its declaration's type and policy. Null when there is no state or no executable, for a model other
   than Native, for a published activity's Test Run, and when the store's read times out or fails transiently.
5. **Details view.** `WorkflowInstanceDetailsView.Variables` (optional, omitted when null): a list of
   `WorkflowVariableView(Key, Name, Value, Presence, IsRedacted, RedactionReason)`. The kernel details service fills
   it: without the sensitive-inspect permission every value is redacted; a declaration whose policy hides its value is
   redacted for everyone (D2); otherwise the value.
6. **Studio.** The run inspector shows the Variables tab when the details carry `variables` or the host advertises
   write history. The tab lists current values first (`RunVariableValues`), then the lifecycle panel when advertised.
7. **Elsa 3 harness.** `ReadRunAsync` adds the root frame to `RunState.Workflow` from the details route, once the run is
   no longer running; the three `#6664:` skips for `RootVariableFrame` are removed.

## Risks

- A terminal checkpoint that the provider no longer keeps would leave an ended run without values: covered by the
  Elsa 3 tests in CI, which read completed runs on the shipped SQLite store.
- Reading the whole checkpoint per details read costs one row read; only the details route and the harness pay it.
