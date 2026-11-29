# Tasks: An Elsa 3 Complete whose outcome is set by an expression

**Input**: [spec.md](spec.md), [plan.md](plan.md)

## Phase 1: Conversion (US2, US4, US5)

- [X] T001 Add `OutcomeCaseCompletes` to `extensions/Elsa3/src/Mapping/Conversion/Elsa3ConversionPlan.cs`
- [X] T002 Add `Elsa3ComputedOutcomeLowering` (script detection, value script, cases, labels, Switch with literal Complete cases) in `extensions/Elsa3/src/Mapping/ActivityMap/Rewrites/`
- [X] T003 Call it from `Elsa3TerminalPlacementRewrite`; keep the non-JavaScript refusal with updated guidance; share the outside-root-flowchart error
- [X] T004 Unit tests in `extensions/Elsa3/tests/Mapping/Tests/Elsa3ComputedOutcomeTests.cs`: reusable shape and graph compile, nested Complete, cap warning, plain-workflow `finish` cases, placement refusal, non-JavaScript and trailing-statement refusals, value script over every accepted and rejected value (Jint)
- [X] T005 Update the two existing tests whose JavaScript example now converts to use a Liquid expression

## Phase 2: Run proof (US1, US2, US3)

- [X] T006 Fixtures `reusable-computed-outcome.json` and `caller-computed-outcome.json`
- [X] T007 `ComputedCompleteOutcomeRunTests`: single, `Done`, `null` and list values route the caller; undeclared value and empty list stop at an incident with the message

## Phase 3: Docs and proof

- [X] T008 `extensions/Elsa3/src/Mapping/README.md` and `docs/reference/elsa3-migration-readiness.md` (FR-012)
- [X] T009 Convert the original JTest sub locally: `Complete1` converts; the remaining SetOutput finding is spec 1244's
- [ ] T010 With spec 1244 merged, the JTest sub and root publish and the workflow-as-activity suite runs (S-15)
- [X] T011 Full `Elsa3.Mapping.Tests` and Elsa 3 import integration tests pass
- [ ] T012 Spec Status: Implemented
