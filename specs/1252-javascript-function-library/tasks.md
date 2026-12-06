# Tasks: Operator-supplied JavaScript function library

**Spec**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md)

## Phase 1 — Settings and loading

- [x] T001 `JavaScriptLibraryOptions`; `FeatureOptions.Libraries`; `JintFeature.Libraries` copied into the options (FR-001)
- [x] T002 `JavaScriptLibraries.Load`: namespace, source, strict parse, top-level rule, duplicate names, the function naming rule, hash, prepared form (FR-002, FR-003, FR-005, FR-006, FR-013)
- [x] T003 `JavaScriptLibraryScopes`: free workflow roots and writes to undeclared names (FR-009, FR-009a)

## Phase 2 — Registration and binding

- [x] T004 `JintFeature.ConfigureServices` loads the libraries, registers them and one declaration per function; startup log (FR-007, FR-016, FR-018)
- [x] T005 `JavaScriptHostFunctions`: clash and reads-variables checks; bind library functions per engine on the namespace object; note use (FR-008, FR-010 to FR-012, FR-017)
- [x] T006 `VF-LIB-001` is reported on the request's warning sink at the first read of a library function (FR-015)
- [x] T007 `JintScriptEvaluators.Create` loads `FeatureOptions.Libraries` (FR-007)

## Phase 3 — Converter and docs

- [x] T008 Undeclared-call guidance names the library route (FR-023)
- [x] T009 Docs: JavaScript `EXTENSION_POINTS.md`, Elsa 3 mapping README and `EXTENSION_POINTS.md`, public API file (FR-026)

## Phase 4 — Tests

- [x] T010 Jint unit tests: loading refusals, binding, by reference, bare calls, record, limits
- [x] T011 Run-level test: Run JavaScript step and input expression call a library function; record on the step
- [x] T012 Background tests (FR-019)
- [x] T013 Converter tests: match, ambiguity, guidance; migration fixture run with a library configured (FR-021 to FR-024)

## Phase 5 — Finish

- [x] T014 Merge the initiative branch in; run `python tools/ci/local_tests.py`
- [x] T015 Spec status Implemented
