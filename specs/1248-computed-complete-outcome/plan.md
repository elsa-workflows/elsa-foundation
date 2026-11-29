# Implementation Plan: An Elsa 3 Complete whose outcome is set by an expression

**Branch**: `agent/claude/3052-computed-complete-outcome` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/1248-computed-complete-outcome/spec.md`

## Summary

The Elsa 3 converter refuses a Complete whose `Outcomes` is JavaScript. It will instead replace the Complete with one Elsa 4
MatchFirst Switch, keeping the Complete's node. The Switch `Value` is a JavaScript script, in Elsa 3 dialect, that runs
the original script once, reads its value as an outcome name or list, and returns the label of one case (or throws).
Each case body is a synthesized Elsa 3 literal Complete, converted by the existing literal path. Converter-only.

## Technical Context

**Language/Version**: C# / .NET 10

**Primary Dependencies**: Acornima (parse the outcome script), the existing Elsa 3 expression rewriter (converts the
composed script), Jint (unit tests evaluate the composed script)

**Testing**: xunit only. `Elsa3.Mapping.Tests` (conversion shape, graph compile, value-script evaluation) and
`Elsa3.Activities.Design.Import.Integration.Tests` (import, publish and run on the real runtime)

**Target Platform**: Elsa 3 import / migration host

**Constraints**: literal-outcome conversions byte-identical (FR-011); no engine, contract or Studio change; pre-stable, no
shims

## Constitution Check

- Sanctioned patterns: the change stays inside the existing `IElsa3NodeRewrite` Strategy (`TerminalPlacement`); the new
  `Elsa3ComputedOutcomeLowering` is an internal static helper of that strategy, not a new extension point.
- No new dependencies; no new extension points, so `EXTENSION_POINTS.md` and the maps do not change.
- Tests: xunit only, no FluentAssertions.

## Design

**D-1 Shape.** `Elsa3TerminalPlacementRewrite.ApplyAsync` first asks `Elsa3ComputedOutcomeLowering.TryGetScript`
whether `Outcomes` is a JavaScript expression with source. If so, the lowering resolves the Elsa 4 Switch
(`Elsa.Activities.Switch.Activities.Switch`) as the node's activity (as the reusable path resolves the graph Complete),
removes the Elsa 3 `Outcomes`, sets `Value`, and adds one `Switch.Case` child per case with label = match and
`caseId` = `case-{n}`. The native structure builder already writes `{ match, caseId, activity }` items.

**D-2 Case bodies.** Each case child is synthesized Elsa 3 JSON: `{ id: "{id}-outcome-{n}", type: "Elsa.Complete",
outcomes: Literal("[...]") }`. It runs through the normal visit, so the existing literal path converts it (graph
Complete, or `finish`) and records its outcomes for the boundary contract (FR-007). The plan records the case Completes
(`OutcomeCaseCompletes`) so the plain-workflow placement check treats them as standing where the original Complete stood.

**D-3 Value script.** `(function (outcomeValue, completeName, declaredOutcomes, outcomeCases, caseLabels, listRefusal)
{ ... })((function () {\n<source>\n})(), ...)`. The source keeps Elsa 3 semantics: a trailing expression gets a
`return`; a trailing `return` is kept; any other trailing statement is refused with the expression conversion's reason
(FR-009); an unparseable source is passed through, so the expression conversion reports it. The classifier never sorts
or mutates the read value (membership comparison only), so the read-only input analysis (#5894) accepts it. The whole
script is then lowered by the standard expression conversion (FR-008), which maps `getOutcome()` and the other host
functions.

**D-4 Cases and labels.** Outcome set = declared (non-empty) plus `Done`, distinct, ordinal order. Singles first, then
subsets by size when lists are lowered (reusable and at most 4 outcomes). Labels: a single outcome's name; a list's JSON
text. A label collision (an outcome named like a list) is refused.

**D-5 Run-time failure.** The script throws `Error("Complete '<name>' got <value>, <reason>. It may complete with ...")`.
Elsa 4 turns a throwing input expression into a retryable `SchedulerWorkPoisoned` incident with the message (verified).

## Project Structure

```text
extensions/Elsa3/src/Mapping/ActivityMap/Rewrites/Elsa3ComputedOutcomeLowering.cs   (new)
extensions/Elsa3/src/Mapping/ActivityMap/Rewrites/Elsa3TerminalPlacementRewrite.cs  (calls it; shared placement error)
extensions/Elsa3/src/Mapping/Conversion/Elsa3ConversionPlan.cs                      (OutcomeCaseCompletes)
extensions/Elsa3/src/Mapping/README.md, docs/reference/elsa3-migration-readiness.md (FR-012)
extensions/Elsa3/tests/Mapping/Tests/Elsa3ComputedOutcomeTests.cs                   (new)
extensions/Elsa3/tests/Activities/Design/Import/Integration/Tests/ComputedCompleteOutcomeRunTests.cs (new)
  + Fixtures/reusable-computed-outcome.json, Fixtures/caller-computed-outcome.json
```
