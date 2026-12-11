# Implementation Plan: Run JavaScript reads and writes workflow state on the kernel host

**Branch**: `claude/6792-kernel-js-variables-52791e` | **Spec**: [spec.md](spec.md) | **Issue**: #6792

## Summary

The engine gives a script step a per-step session over the workflow state it sees: variable reads go through the
engine's own reads (versioned, nearest scope first), and every write (variables, outputs, correlation id, instance name)
is buffered on the session and applied in the step's `Complete`, beside its captures, so it commits with the step's turn.
The host adapts that session to the JavaScript evaluator's existing `IScriptVariableSession` and `IScriptWorkflowState`,
which already serve `variables`, `getVariable`, `setVariable` and `workflowState` for the old core. The mapper fills the
session's variable list from the read and write plans publication already pins on the node. The publish refusal goes.

**Interim (ADR 0101 slice 3, #6779).** Today Run JavaScript runs in its Native twin through `ActivityContext.Scripts`.
ADR 0101 removes `Scripts` from the context and has no variable surface for a leaf. This plan wires the session through
the twin because that is what runs today; slice 3 moves the wiring into the module class and decides the contract shape.
The engine half (the session and its commit in `Native/Model`) is engine vocabulary under ADR 0101 decision 1 and is
expected to stay. Every new type and member carries a `<remarks>` naming slice 3.

## Technical Context

- C# / .NET 10, xunit (no FluentAssertions).
- Projects touched: `Workflows/Runtime/Native/Activities` (contract-only), `Workflows/Runtime/Native/Model`
  (contract-only), `Workflows/Runtime/KernelHost`, `Workflows/Runtime/KernelInProcessHosting`; tests in
  `tests/Workflows/Runtime/KernelHost/Tests`.
- Native projects are `KernelContractOnly`: they cannot reference the Expressions packages, so the evaluator adapters
  live in KernelInProcessHosting.

## Constitution Check

- Smallest change that works; no new package, no new registration, no new extension point.
- No duplication of the evaluator's script surface: the existing `IScriptVariableSession` / `IScriptWorkflowState`
  contracts are implemented, not re-invented.
- Tests: unit tests on the kernel engine with the host's real Jint evaluator; no integration run (repo rule).

## Design

1. **Native contract (Activities, `Authoring.cs`).**
   - `INativeStepState`: `VariableNames`, `ReadVariable(name)` → `NativeVariableRead(Found, Value, Refusal)`,
     `IsReadOnly(name)`, `WriteVariable(name, value)`, `TryGetOutput(name, out value)`, `SetOutput(name, value)`,
     `CorrelationId { get; set; }`, `InstanceName { get; set; }`.
   - `ActivityContext.StepState` (`INativeStepState?`), set for a leaf's execution (a script node is a leaf).
   - `INativeScripts.EvaluateAsync(script, arguments, undefinedAsNull, INativeStepState? state, ct)`, a default
     interface method that falls back to the existing overload, so stub engines keep compiling.
   - The twin `RunJavaScript` passes `context.StepState`.
2. **Node (Model, `Authoring.cs`).** `Node.Script` (`ScriptAccess?`): the variables the script may read and write
   (`HostVariableRead` list, nearest first), the read-only names (loop items and indexes) and whether it may use
   `workflowState`. Part of the node's recovery material and of the structured-migration comparison.
3. **Engine (Model).**
   - `Burst.Context(frame)` gives a node with `Script` a `StepState` (new `ScriptStepState`), kept by frame id for the turn.
   - Reads: a candidate's Native variable through `Burst.Read(frame, variable)`, which records the read for the lost-update
     rule. A refused candidate latches its refusal; the host faults the step after the script returns.
   - Writes: buffered; the last write of a name wins; a read after a write returns the written value. A write to a name
     that is no candidate, unmapped or read-only throws `NativeScriptCompletionException` (`javascript.variable.refused`).
   - `Complete(frame, …)`: takes the frame's session; checks every output (as Set Output does), every label (string, at
     most `NativeLabels.MaxValueBytes`), every variable write's null contract (`Admits`), then `RefusesLostUpdate` over the
     writes and the captures; then applies labels, outputs, writes, and captures last. Any refusal faults the step with
     nothing applied. `Fail` drops the session.
   - `Output` and `Label` are split into a check and an apply, which the intrinsics and the session share.
4. **Mapper (KernelHost).** For a node whose metadata carries a script body read plan, a may-write set, a may-write-every
   mark or `accessesWorkflowState`, `Node.Script` lists the pinned names (resolved with `ResolveVariable`, refusals kept),
   the fallback candidates, then every variable visible where the node runs (`VariableReads` with an empty marker);
   read-only names are the iteration variables of the enclosing loops; null contracts are added for the workflow variables
   it may write. No rule names Run JavaScript.
5. **Host (KernelInProcessHosting).** `JintNativeScripts` builds `KernelScriptVariables : IScriptVariableSession` and
   `KernelScriptWorkflowState : IScriptWorkflowState` over the step state and passes them in the evaluation request; after
   evaluation a latched read refusal faults the step (`javascript.variable.refused`).
6. **Refusal removed.** `KernelHostCapabilities.ScriptUsesVariables`, `ScriptVariablesUnavailable` and
   `WorkflowsRuntimeKernelInProcessHostingFeature.ScriptVariableUse` are deleted; the refusal test becomes a test that the
   same scripts map.

## Project Structure

```text
essentials/src/Workflows/Runtime/Native/Activities/Authoring.cs        # INativeStepState, StepState, INativeScripts overload
essentials/src/Workflows/Runtime/Native/Activities/Activities.cs       # twin passes StepState
essentials/src/Workflows/Runtime/Native/Model/Authoring.cs             # Node.Script, ScriptAccess
essentials/src/Workflows/Runtime/Native/Model/ScriptStepState.cs       # new: the session
essentials/src/Workflows/Runtime/Native/Model/NativeModel.cs           # Context, Complete, Fail
essentials/src/Workflows/Runtime/Native/Model/IntrinsicEffects.cs      # Output/Label check + apply
essentials/src/Workflows/Runtime/Native/Model/RecoveryMaterial.cs      # describe Node.Script
essentials/src/Workflows/Runtime/Native/Model/StructuredMigration.cs   # compare Node.Script
essentials/src/Workflows/Runtime/KernelHost/NativeExecutableMapper.cs  # map Node.Script
essentials/src/Workflows/Runtime/KernelHost/KernelHostCapabilities.cs  # refusal removed
essentials/src/Workflows/Runtime/KernelInProcessHosting/JintNativeScripts.cs (+ adapters)
essentials/src/Workflows/Runtime/KernelInProcessHosting/WorkflowsRuntimeKernelInProcessHostingFeature.cs
essentials/tests/Workflows/Runtime/KernelHost/Tests/ScriptWorkflowStateKernelTests.cs  # new
essentials/tests/Workflows/Runtime/KernelHost/Tests/MappingRefusalTests.cs             # refusal test inverted
```

## Complexity Tracking

- A label set by a script cannot be rolled back if a later label of the same step is refused by the actor for a reason
  the engine does not pre-check (the 64-label cap). Both labels are built-in names, so this needs a workflow that already
  holds 64 labels; accepted and noted.
