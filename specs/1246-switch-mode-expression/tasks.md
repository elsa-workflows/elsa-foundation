# Tasks: An Elsa 3 Switch whose mode is set by an expression

**Input**: [spec.md](spec.md), [plan.md](plan.md)

## Phase 1: Converter

- [X] T001 Read a JavaScript mode as a function body (`TryModeScript`), refusing other languages and lost completion values, in `extensions/Elsa3/src/Mapping/ActivityMap/Rewrites/Elsa3SwitchValueSynthesisRewrite.cs` (FR-003, FR-006)
- [X] T002 Compose the mode-guarded case condition (`ModeGuardedCondition`), with the MatchFirst earlier-case rule and the unknown-mode fault, in the same file (FR-001, FR-002, FR-004, FR-005)
- [X] T003 Convert a no-case Switch as MatchFirst with a warning (FR-010)
- [X] T004 Add `SwitchModeAtRunTime` to `extensions/Elsa3/src/Models/Elsa3ActivityDiagnosticCodes.cs` and `extensions/Elsa3/src/Migration/Tooling/Elsa3MigrationCodeTable.cs` (FR-009)

## Phase 2: Tests (xunit)

- [X] T005 [P] Unit tests in `extensions/Elsa3/tests/Mapping/Tests/Elsa3SwitchModeExpressionTests.cs`: JTest shape with flowchart bodies, FlowSwitch, refusals, no cases, MatchAny body safety (US1, US4, FR-007)
- [X] T006 [P] Run tests in `extensions/Elsa3/tests/Activities/Design/Import/Integration/Tests/SwitchMatchAnyRunTests.cs`: every accepted mode value, no match, unknown modes fault (US2, US3, SC-003)
- [X] T007 Update the expression-mode refusal case in `Elsa3ConversionDiagnosticsTests.cs` to a Liquid mode, and add the code to `Elsa3ActivityMapCoverageTests.cs`

## Phase 3: Docs and evidence

- [X] T008 [P] Describe the conversion in `extensions/Elsa3/src/Mapping/README.md` and `specs/236-elsa3-activity-map/contracts/diagnostic-codes.md` (FR-012)
- [X] T009 Run `workflows assess` on the original `branching-flows.json`; no error for `SwitchACtivity1` (SC-001)
- [X] T010 Tell S-15 the PR, so it drops the MatchFirst adjustment in `adjusted/branching-flows.json`

## Follow-up outside this spec's PR

- SC-002 is confirmed by S-15's rerun of the branching suites on the Migration host (spec 1235), which owns the JTest
  corpus and its adjustments.
