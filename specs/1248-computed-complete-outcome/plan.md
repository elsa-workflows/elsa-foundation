# Implementation Plan: Complete and finish take their outcome from an expression

**Branch**: `agent/claude/3052-computed-complete-outcome` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

## Summary

The graph Complete gets a `computedOutcome` input bound to an expression. Publication counts it as reaching every
emitted outcome. At run time the Complete reads the value's shape and the reusable activity's boundary matches each name
against its declared outcomes; both fault for real (an activity fault, not a retryable poisoned work item). The Elsa 3
converter carries a JavaScript `Outcomes` script over to `computedOutcome`.

## Technical Context

**Language/Version**: C# / .NET 10; Studio TypeScript (only if the generic editor needs it)

**Testing**: xunit only. `Elsa.Activities.Graph.Tests` (publish validation), `Elsa.Activities.Behavioral.Tests` (runtime
through the workflow execution harness), `Elsa3.Mapping.Tests` (conversion, graph provider validate and compile),
`Elsa3.Activities.Design.Import.Integration.Tests` (import, publish and run on the real runtime). Studio checked live.

**Constraints**: literal Complete and literal conversions unchanged; classic runtime first (native kernel Complete: #6279, `finish`: #6798);
pre-stable, no shims.

## Constitution Check

- The change extends an existing activity (a new input on `Complete`) and the existing graph design provider and
  boundary activity. No new extension point; `EXTENSION_POINTS.md` (Graph Runtime) describes the new input.
- The activity contract surface baseline is regenerated with `ELSA_UPDATE_ACTIVITY_CONTRACT_BASELINE=1`.
- xunit only.

## Design

**D-1 Input.** `Complete.ComputedOutcome` (`computedOutcome`, `object?`, an Any input arriving as `JsonElement`). The node
computes its outcome when the input is bound to anything but an absent or null literal (the compiler or harness may bind
an unset input as a null literal); an expression evaluating to null still computes `done`.

**D-2 Publish** (`GraphActivityProvider`). A Complete with `computedOutcome` set: with `outcome`/`outcomes` also set →
`activity.graph.complete.outcome-conflict`; bound to a literal (`Literal`, `Object` or `Default` expression type) or to a blank value →
`activity.graph.complete.computed-outcome-expression-required`; otherwise it reaches every emitted outcome, so
`outcome-mapping-required` is satisfied, and the descriptor's `completeOutcomes` routes list every emitted outcome.

**D-3 Run time, Complete.** Reads the value: null/undefined → `["done"]`; a non-empty string → `[name]`; a non-empty list
of non-empty strings → its distinct names. Anything else → `RuntimeStructuralContinuation.Faulted`
(`activity.graph.complete.computed-outcome-invalid`), naming the node and the value. The notification carries the names,
the raw value and the node's label (display name, else its body node id from `activity.invocationOrigin`, else its
authored id).

**D-4 Run time, boundary** (`GraphActivity`). Each name matches a `completeOutcomes` entry by reference key, else by
boundary outcome name (only for a computed exit), exactly. No match → the existing
`activity.graph.complete.outcome-unknown` fault, whose message for a computed exit names the Complete, the value, the
unmatched name and every declared outcome. Names resolving to one outcome complete with it once. A reference key wins
over another outcome's equal name.

**D-5 Converter.** `TryReadOutcomes` returns a JavaScript `Outcomes` as an `Object`-typed expression; in a reusable
workflow it becomes `computedOutcome` (the property conversion lowers it like any script) and every declared outcome plus
`Done` is recorded as reached. In a plain workflow's root flowchart it becomes `finish`'s `outcome` expression.

**D-6 `finish`** (coordinator 2026-11-29: take the expression, throw on a malformed value). The compiler accepts an expression on `finish`'s outcome, typed as
the expression declares (`Any` for a converted script) and nullable; the literal check applies to literals only. The
executor materializes it: null → `Done`, a non-empty string or a one-element list of one → that outcome, anything else throws a clear message, which
poisons the work item (a retryable incident). An intrinsic fault path is rejected (spec option C).

## Project Structure

```text
essentials/src/Activities/Graph/Runtime/Activities/Complete.cs, GraphActivity.cs; Runtime/GraphCompleteNotification.cs
essentials/src/Activities/Graph/Design/Services/GraphActivityProvider.cs
essentials/src/Workflows/Publishing/Elsa.Workflows.Publishing/Services/ExecutableNodeCompiler.cs
essentials/src/Workflows/Runtime/Elsa.Workflows.Runtime/Services/Values/WorkflowIntrinsicExecutor.cs
essentials/tests/Activities/Behavioral/Tests/GraphBoundaryCompleteTests.cs
essentials/tests/Activities/Graph/Tests/GraphActivityProviderTests.cs
essentials/tests/Activities/Design/Tests/Contracts/activity-contract-surface.baseline.json
extensions/Elsa3/src/Mapping/ActivityMap/Rewrites/Elsa3TerminalPlacementRewrite.cs
extensions/Elsa3/tests/Mapping/Tests/Elsa3ComputedOutcomeTests.cs
extensions/Elsa3/tests/Activities/Design/Import/Integration/Tests/ComputedCompleteOutcomeRunTests.cs (+ 2 fixtures)
docs/reference/activity-definition-authoring-composition.md, docs/reference/elsa3-migration-readiness.md,
extensions/Elsa3/src/Mapping/README.md, essentials/src/Activities/Graph/Runtime/EXTENSION_POINTS.md
```
