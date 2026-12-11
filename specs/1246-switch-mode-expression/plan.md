# Implementation Plan: An Elsa 3 Switch whose mode is set by an expression

**Branch**: `agent/claude/3052-switch-mode-expression` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

## Summary

The converter keeps one Elsa 4 Switch for an Elsa 3 Switch or FlowSwitch whose `Mode` is JavaScript. It runs as MatchAny,
and each case's Boolean condition reads the mode (option C in the spec). Converter only; no engine, contract or Studio change.

## Technical Context

**Language/Version**: C# / .NET 10
**Primary Dependencies**: Acornima (already used by the rewrite to parse case conditions)
**Testing**: xunit only. Mapping unit tests plus `Elsa3ImportHost` import-publish-run tests.
**Project Type**: library (Elsa 3 conversion extension)
**Constraints**: pre-stable, no shims; literal-mode output unchanged (FR-011)

## Constitution Check

- Sanctioned pattern: the change stays inside the existing `IElsa3NodeRewrite` strategy (`SwitchValueSynthesis`). No new
  extension point, service or registration.
- Tests: xunit only, risk-based (ADR 0080): unit tests for conversion shape and refusals, run tests for selection and fault.
- No new dependency. Docs updated where the rewrite is described (README, diagnostic-code contract).

## Design

`Elsa3SwitchValueSynthesisRewrite.ApplyAsync`:

1. **Mode**. A literal keeps today's path. A non-literal mode goes to `TryModeScript`. JavaScript only. The source is
   parsed with top-level `return` allowed. The last statement decides the body:
   - an expression gets `return`;
   - a `return` stays;
   - an empty script is `return undefined;`;
   - anything else is refused (`ELS3-ACTIVITY-UNSUPPORTED-MODE`), as the expression rewriter refuses a lost completion
     value.
2. **No cases** (FR-010). Warn with `ELS3-BEHAVIOUR-SWITCH-MODE-AT-RUN-TIME`, drop the mode, and convert as MatchFirst.
3. **Cases**. Use the MatchAny path, and warn with the same code. Each case condition is `ModeGuardedCondition`:

   ```js
   (() => {
     const $elsa3SwitchMode = (() => { <mode body> })();          // first, as Elsa 3 evaluated its Mode input
     const $elsa3SwitchModeName = /* trimmed, lower-cased when a string */;
     const $elsa3SwitchMatchesAny = /* 1 | '1' | 'matchany' */;
     if (!$elsa3SwitchMatchesAny && !(/* undefined | null | 0 | '0' | 'matchfirst' */)) {
       throw new Error("Switch '<name>' has mode " + shown + '; the mode must be ...');
     }
     const $elsa3SwitchMatches = [ !!(cond_0), ..., !!(cond_n) ];   // every condition, in case order, as Elsa 3
     return $elsa3SwitchMatchesAny ? $elsa3SwitchMatches[i] : $elsa3SwitchMatches.indexOf(true) === i;
   })()
   ```

   Arrow functions keep the expression rewriter's refusal of top-level `this` and `arguments` (it treats arrows as
   transparent). The `$elsa3` prefix keeps the helpers from hiding an author's name. The warning is raised, and the
   conditions composed, only when the rewrite refused no case for its label or condition shape; later refusals (the
   MatchAny Break/Done checks, the expression rewriter) still refuse the conversion, alongside the warning. A refusal the expression rewriter raises inside the mode or a
   condition is reported once per case, at the case's condition property; the conversion is refused either way.

   The composed source is Elsa 3 JavaScript, so the expression rewriter converts it like any other condition (FR-008):
   host functions, variable reads and the strict-mode check.
4. The MatchAny structure field is set, so `Elsa3SwitchSafety` applies the MatchAny body checks unchanged (FR-007).

New code `Elsa3ActivityDiagnosticCodes.SwitchModeAtRunTime`, registered in `Elsa3MigrationCodeTable` (Patch), the
coverage test's rewrite-raised list, the spec 236 diagnostic-code contract and the Mapping README.

## Project Structure

```text
extensions/Elsa3/src/Mapping/ActivityMap/Rewrites/Elsa3SwitchValueSynthesisRewrite.cs   # the rewrite
extensions/Elsa3/src/Models/Elsa3ActivityDiagnosticCodes.cs                              # new behaviour code
extensions/Elsa3/src/Migration/Tooling/Elsa3MigrationCodeTable.cs                        # report entry
extensions/Elsa3/src/Mapping/README.md                                                   # conversion notes
specs/236-elsa3-activity-map/contracts/diagnostic-codes.md                               # code contract
extensions/Elsa3/tests/Mapping/Tests/Elsa3SwitchModeExpressionTests.cs                   # new unit tests
extensions/Elsa3/tests/Activities/Design/Import/Integration/Tests/SwitchMatchAnyRunTests.cs  # run tests
```

## Verification

- `Elsa3.Mapping.Tests` and the `SwitchMatchAnyRunTests` class of the import integration tests.
- FR-005 ordering: `ActivityInputHydrator.Hydrate` binds the complete pinned snapshot, every case condition included,
  before `Switch.ExecuteStructureAsync` schedules anything. An unknown mode therefore faults the Switch before any body
  or the default starts; the run test asserts that none of them has an execution record.
- `workflows assess` on the original JTest `branching-flows.json`: no error for `SwitchACtivity1`.
- S-15 reruns the branching suites with the MatchFirst adjustment dropped (SC-002).
