# Implementation Plan: Dispatch a workflow chosen by an expression

**Spec**: [spec.md](spec.md) · **Branch**: `claude/3052-computed-dispatch-target-1b76d9` · **PR**: #6637, into
`initiative/3052-elsa3-to-elsa4-conversion`

## Summary

A `DispatchWorkflow` target that is a literal keeps today's path; only the publications that count for it change (FR-004). A target that is an expression gets no pin
and no dependency at publication, a marker on the compiled node, and is resolved by the activity when it runs, with
the check and the tenant rule publication uses (FR-004). The converter stops refusing a computed target and reports it. A draft validator warns the
author.

## Constitution and constraints

- No new module, feature or dependency edge: every change is inside modules that already reference what they need
  (`DispatchWorkflow.Design` already references `DispatchWorkflow.Runtime`; both already use
  `IWorkflowExecutableSourceReferenceStore` and `IWorkflowExecutableStore`).
- ADR 0043 and ADR 0040 each get an amendment, proposed by this spec and approved by the architect on the pull
  request (decided 2026-12-07). The child start for a computed target uses a new start authority,
  `WorkflowExecutableStartAuthorityKind.CommittedDispatch`: `ChildStartExecutor` asks for it when the dispatch record
  carries `runtime.dispatch.targetResolvedAtRunTime`, and `WorkflowStartDispatcher` grants it only to the exact
  `Pending` or `Started` record that names this child, executable and start context (a redelivery for a child that
  already exists is answered from that child). The record's `ChildSource` stays
  the child's source provenance. Retention needs no code: `IWorkflowDispatchRetentionRootStore` already lists the
  executables of `Pending` and `Started` dispatch records as collection roots.
- Tests are xunit only. Pre-stable: no shim for the old refusal; changed converter fixtures and golden reports are
  regenerated.

## Design

### 1. One eligibility rule, shared (FR-004, G2 to G4)

New `DispatchTargetResolver` in `DispatchWorkflow/Runtime/Services`. `ListCandidatesAsync` takes the tenant id and
the definition id and gives the live published source references that count; `ResolveAsync` takes those candidates
and the executable store. Output: either the chosen `(WorkflowExecutable, WorkflowExecutableSourceReference)` or a
refusal reason (`not-published`, `ambiguous`, `republish-needed`, missing or inconsistent executable).

- `DispatchPinSource` calls it for a literal target and keeps its present exceptions and messages by mapping each
  reason to the exception it throws today (`WorkflowExecutableTargetNotPublishedException` for none, `ArgumentException`
  for the rest). Its output for literal targets whose workflows are published in the parent's tenant only must be
  byte-identical (FR-002, SC-002).
- Both callers take their candidates from `DispatchTargetResolver.ListCandidatesAsync`: the live Published references
  of the one definition, of the parent's tenant or without a tenant. It reads them with
  `ListAllByDefinitionAsync`, which sets the new `DefinitionId` of `WorkflowExecutableSourceReferencePageQuery`. The
  in-memory store filters on it; the EF store answers it from its existing `(scope, definition)` index, so no
  migration is needed. A reader that ignores the member is still correct: the helper filters the pages again.
- `DispatchWorkflow` calls it at run time for a computed target.

### 2. Publication (FR-001, FR-010, FR-012)

`DispatchPinSource.GetContributionAsync`, per dispatch node:

- `SecretBindingDiagnostics.ThrowIfSecretRead` first, as today.
- Unbound target, or a literal that is blank or not a string: today's `ArgumentException`.
- Literal: today's path, with the candidates of FR-004.
- Anything else: no pin, no dependency, no input validation. One metadata claim
  `DispatchWorkflowConstants.ComputedTargetMetadataKey` = `"true"`.

`[RefusesSecretBinding(WorkflowDefinitionId, …)]` changes its reason to `PersistedByActivity`.

### 3. Run time (FR-004 to FR-009)

`DispatchWorkflow.ExecuteAsync`:

- Pin metadata present: today's path, unchanged.
- No pin and the computed marker present: evaluate nothing new (the input is already evaluated), then
  - blank value: `Fault(new ActivityFault("dispatch.target-not-eligible", …))`, reason `no-id`;
  - resolve with `DispatchTargetResolver` for the parent execution's tenant (publications of that tenant and those
    without a tenant, the rule the runtime applies to a start in a named tenant); a refusal faults with its reason,
    except a missing or inconsistent stored executable, which is a store defect and throws `InvalidOperationException`. The
    message names the id, cut to 200 characters;
  - build a `DispatchWorkflowPin` from the result and continue with the existing code from the input validation on.
    `hasRetainedEdge` is false for such a node, so the start payload carries the source provenance. The step writes
    `runtime.dispatch.targetResolvedAtRunTime` on the dispatch record, and the child start uses the
    `CommittedDispatch` authority (FR-007). `ChildStartExecutor` asks for it only when it read the durable dispatch
    record; a composition without a dispatch store keeps the ordinary start, which needs a live publication.
- Neither: today's exception.

`WorkflowDefinitionId` stays a required `string` input. The value model refuses a null (`VF-ACT-004`) and a value
that is not text before the activity runs, as for every required input; the tests document it.

The fault has one code. Its reason is in the message only: `ActivityFault`'s category and fault type are the
author's own classification and are left alone.

### 4. Draft validator (FR-017)

`DispatchComputedTargetValidator : IDraftValidator` in `DispatchWorkflow/Design/Services`, registered beside
`BulkDispatchSlotValidator`. For each `DispatchWorkflow` node whose `WorkflowDefinitionId` argument is bound and not a
literal: `ValidationError("{nodeId}/inputs/WorkflowDefinitionId", "DispatchWorkflow/ComputedTarget", text)` with
`Severity = ValidationSeverities.Warning`. The text is FR-017's.

The field note is the input's `Description` on `[ActivityInput]`, which the generic editor shows. It is shown for a
literal as well, because the generic editor has no description per syntax; its first words say when it applies ("With
an expression: …"). No Studio code changes.

### 5. Converter (FR-018 to FR-022)

- `Elsa3BuiltInActivityMap.Entries`: `WorkflowDefinitionId` on `ExecuteWorkflow` and `DispatchWorkflow` moves from
  `LiteralOnly` to a new contract `DispatchTarget`: a literal passes as today; an expression is carried, declared as
  text, and raises `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`.
- `Elsa3ActivityNormalizer`: the `Outside(...)` branch for a computed target is removed; `ComputedTargetGuidance`
  becomes the guidance of the new warning.
- `CheckDispatchInputs`: with no literal target it already carries the map with the existing warning; verify and test.
- `Elsa3BulkDispatchChildRewrite`: `TargetId` returns the literal or marks the target computed. For a computed target:
  carry the expression on the `Dispatch` node, skip `Declared`, build `Inputs` with a script that passes the static
  entries and the item (FR-021), raise `ELS3-BEHAVIOUR-BULK-DISPATCH-TARGET-COMPUTED` and
  `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`.
- `MissingTargetDetector` and the report: list definitions with a computed target under Take into account (FR-020).
- Code table and `Elsa3ActivityDiagnosticCodes`: two new codes.

### 6. BPMN export (FR-015)

Write `elsa:workflowDefinitionId` only for a literal target. Verify what export does today with a non-literal
argument before changing anything; add a test either way.

### 7. Documentation and fixtures (FR-023)

Activity README, `EXTENSION_POINTS.md`, converter mapping README, the 1245 acceptance fixture.

## Test plan

| Area | Project | Tests |
|---|---|---|
| Publication | `Elsa.Activities.DispatchWorkflow.Tests` | computed target: marker, no dependency, no pin, publishes with nothing else published; a literal published in the parent's tenant unchanged (the existing pin tests stay green); secret read refused; blank literal refused |
| Run time | same | resolves the published version when the step runs; republish before the step; each not-eligible reason faults with no dispatch record; other tenant reads as `not-published`; awaited form; a source replaced or retired before child start still starts the chosen version, and no other; the committed-dispatch authority is refused for a record that is missing, ended, of a pinned target or of another start context |
| Validator | same | warning for an expression, none for a literal, severity warning, path at the input |
| Converter | `Elsa3` mapping tests | Execute and Dispatch with a computed id convert with the warning and without refusal; bulk with a computed id converts with both warnings and the unfiltered inputs script; literal cases unchanged |
| Report | `Elsa3` migration tests | computed-target entry; no expression text in the report |
| Tenant rule for a literal | `Elsa.Activities.DispatchWorkflow.Tests` | a literal published without a tenant is pinned for a parent in a tenant; two executables (own tenant, no tenant) are ambiguous; another tenant's publication is refused |
| By-definition read | `Elsa.Workflows.Runtime.Tests`, EF persistence tests | one definition within scope and liveness; paging and cursor bound to the definition; a reader that ignores the member; the publication and run-time lookups ask for one definition |
| Redrive | `Elsa.Activities.DispatchWorkflow.Tests` | a redriven dispatch with a computed target starts the version the step chose after the workflow was published again |

Run with `python tools/ci/local_tests.py` (spec 1251).

## Order

1. Resolver, publication, run time, validator, their tests.
2. Converter for Execute and Dispatch, report, code table, tests.
3. Bulk conversion (after the coordinator has seen FR-021), tests.
4. BPMN export check, documentation, fixture.
5. Status line to `Implemented` in the finishing commit.

## Risks

- **Executable hash drift for literal targets.** Guarded by leaving the literal path's claims untouched and by the
  existing design tests.
- **The input binding types the target as `String`.** A JavaScript expression must be declared as giving text, as the
  converter already does for other text inputs bound to scripts. Found in step 2; if publication refuses an untyped
  script on this input, the converter declares the type and Studio's editor already does for hand-authored
  expressions.
- **Golden reports.** The converter's golden files change where a computed target appears; regenerate with
  `ELSA3_MIGRATION_UPDATE_GOLDEN=1` and read the diff.
