# Implementation Plan: Engine intrinsics in a reusable activity body

**Branch**: `agent/claude/3052-spec1244-impl` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

## Summary

Let a graph (reusable activity) body hold Set of its own variables, Correlate and Set Name, beside today's Set Output and
Set of a native-container variable. The graph compiler accepts and compiles them as local intrinsic nodes; placement
carries them into the caller; at run time a body Set of the boundary's own variable commits into the boundary's variable
row through the same row judgement a step's session write uses (spec 1241), and Correlate/Set Name act on the running
workflow as they already do at workflow level. The Elsa 3 converter then stops refusing these nodes in a reusable,
converts Set Output to the native graph Set Output (no synthesized `output.{hash}` variable), and refuses Finish with
its own code and guidance.

## Technical Context

**Language/Version**: C# / .NET (repo default); TypeScript for Studio
**Testing**: xunit only (no FluentAssertions); vitest for Studio
**Constraints**: Runtime never references Design; no `InternalsVisibleTo` across domains; ADR 0092 D-9 one commit rule
(frames and rows); no ADR change (spec "Rule and boundary").

## Constitution Check

- No new pattern kind and no new extension point: the row judgement moves from the internal `ClosedScopeRowCommit`
  (Activities.Runtime) into the existing public helper `ClosedScopeVariableRows` (Workflows.Runtime), which both the
  step commit and the intrinsic executor call. Catalog rows that describe the graph compiler fingerprint and the
  body-intrinsic surface are updated.
- Tests per framework §2.23: behaviour tests for the compiler, placement, runtime and converter changes.

## Design

### Graph compiler (FR-001, FR-002, FR-005, FR-006, FR-007, FR-014)

`GraphActivityProvider`:

1. The intrinsic allow-list accepts `elsa.intrinsic.set-correlation-id@1` and `elsa.intrinsic.set-instance-name@1`
   beside Set Output and Set; the `activity.graph.intrinsic-unsupported` message lists what is supported.
2. `LocalVariableTarget` resolves a Set whose target scope is `workflow` or `activity-graph` to the graph's own
   variable (exactly one declaration); a native container target stays as today. Message and descriptor of
   `activity.graph.set-local-target-invalid` name the graph's own variables.
3. Compilation emits the body Set of a graph variable with its variable reference scope rewritten to the template's
   own graph scope id, so placement's existing remapper turns it into the placed boundary id. Correlate and Set Name
   compile as local intrinsic nodes (`set-correlation-id:{nodeId}`, `set-instance-name:{nodeId}`) with one `value`
   binding typed `String`.
4. `ValidateWriteOrder` counts body Set intrinsics (already, via the shared analyzer: verify).
5. Fingerprint `elsa.activity-graph/compiler/5.2.0`; `GraphReleaseOccurrenceInspector` accepts it.

### Placement (FR-008)

`ActivityTemplatePlacer.DescribeOriginalLocalScopes` and `ActivityTemplateOriginalResultReadFacts` accept the two
identity intrinsics; a body Set's visible scopes include the boundary (the graph scope it targets).

### Runtime (FR-003, FR-004, FR-015)

`WorkflowIntrinsicExecutor.ExecuteVariableWriteAsync`: when the target scope is the nearest closed boundary's placed
node id and no native frame below the boundary declares it, the write goes to the boundary's variable row: re-encode
with the row's driver, judge with the shared row judgement (writer `Intrinsic`), emit the row as a durable value change
and the record in the intrinsic's variable writes. A value whose policy needs encryption or external storage faults the
step and writes nothing. Nothing above the boundary is ever a target.

### Converter (FR-009, FR-010, FR-013)

- `Elsa3DefinitionConverter.RefuseIntrinsics` refuses only Finish (`ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED`);
  `ELS3-ACTIVITY-REUSABLE-INTRINSIC-UNSUPPORTED` is retired.
- `Elsa3ReusableOutputWriteRewrite` converts a reusable Set Output naming a declared output (case-insensitive) to the
  graph Set Output with the declared name; an undeclared name is refused with `ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT`.
- The reusable's Set Variable targets its own variables with scope `workflow`; Correlate/Set Name pass through.

### Studio (FR-011)

The graph designer's palette offers Correlate and Set Name; the Set Variable target picker lists the graph's own
variables; publish diagnostics focus the node (existing mechanism).

### Docs (FR-012)

Readiness guide, Elsa 3 mapping README, converter guidance strings, graph authoring reference, runtime variable
lifecycle, extension-point catalogs.
