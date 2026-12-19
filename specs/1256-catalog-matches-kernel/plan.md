# Implementation Plan: Studio's catalog matches what the kernel runs

**Branch**: `agent/claude/catalog-matches-kernel` | **Date**: 2026-12-11 | **Spec**: [spec.md](spec.md)

## Summary

The catalog (`ClrAssemblyScanner`) reads activity attributes. Four fixes:

1. Send HTTP Request (`extensions/Http/src/Activities/Activities/SendHttpRequest.cs`): declare
   `[ActivityOutcome(HttpActivityOutcomes.ResponseTooLarge)]` (new constant, the kernel's
   `SendHttpRequest.TooLargeOutcome`) and `DefaultValue = "00:01:00"` on `Timeout`.
2. HTTP Endpoint (`extensions/Http/src/Activities/Activities/HttpEndpoint.cs`): `DefaultValue = "false"` on
   `CanStartWorkflow` and `DefaultValue = "[\"GET\"]"` on `SupportedMethods`. The scanner today reads a collection's
   default as a JSON string; it learns to read a JSON array default for a collection input (FR-004).
   `NativeActivityShapes.AbsentDefaults` stays for workflows published before (FR-010).
3. Switch: a new attribute `ActivityCaseOutcomesAttribute(slotName)` in `Elsa.Activities.Runtime.Core.Attributes`, with
   `ModeProperty` and `EveryMatchMode`. The scanner writes it into the `elsa.outcomes` facet as
   `dynamicOutcomes: { kind: "labelPerCase", slot, modeProperty, everyMatchMode }`. It has no `source`, so readers that
   only know `valuePerItem` (Studio's adapter, the Elsa 3 resolver, the script-outcome validator) skip it (FR-006).
4. For Each on the kernel (`essentials/src/Workflows/Runtime/Native/Model/Activities.cs`): a new `ExposeIndex` input
   (`JsonNode?`, read as the publication reads it: JSON false, or text that reads as false, hides). A pass without the
   index carries it in the child's tag, so `IterationOf` and `PrepareRetry` still know the pass (FR-008). The callbacks
   after entry get an activity without inputs (`RestoreActivity`), so the decision is pinned in `ForEachState` with the
   items. Unset, the input is on.
   `NativeActivityShapes` drops its `Unmodelled` rule, so the binding passes by name. `NativeExecutableMapper` stops
   refusing reads that a hidden index used to shadow (FR-009).
5. An `Object`-syntax collection default (Create User Task's actions) stays JSON text: the designer parses that syntax
   itself.

## Technical Context

C# / .NET, xunit. Tests: `essentials/tests/Activities/Design/Tests` (scanner, contract surface baseline),
`extensions/Http/tests` (HTTP activity attributes), `essentials/tests/Workflows/Runtime/KernelHost/Tests` (mapper and
in-process kernel turns).

## Constitution Check

- Unit tests with xunit only; no integration or whole-host runs locally.
- The contract-surface baseline is regenerated (pre-stable regeneration rule).
- No new extension point: the attribute is a declaration read by the scanner.

## Risks

- A declared default compiles as a literal for an empty input. On the old core, Send HTTP Request then uses 60 s
  instead of `HttpActivityOptions.DefaultTimeout`. Accepted: the kernel is the source of truth.
- `NativeActivityShapes.cs` and `NativeExecutableMapper.cs` are edited by parallel sessions; keep the edits small.
