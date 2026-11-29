# Tasks: HttpEndpoint file upload and the Elsa 3 file variables

**Input**: [spec.md](spec.md), [plan.md](plan.md)
**Tests**: xunit only. Each implementation task lands with its tests.

## Phase 1: Core `File` kind (US1 prerequisite)

- [x] T001 Add `WorkflowFile` in `essentials/src/Primitives/Primitives/Models/WorkflowFile.cs`. Includes `FromBytes`,
  which strips paths and defaults the content type.
- [x] T002 Map `WorkflowFile` to the bare alias `File` in `TypeAliasConvention`, and add the `File` descriptor in
  `DefaultVariableTypeDescriptorProvider`.
- [x] T003 [P] Tests in `essentials/tests/Primitives/Tests` and the expressions descriptor tests: alias, JSON shape,
  factory.

## Phase 2: HTTP ingress (US1, US2)

- [x] T004 `HttpRequestModel`: add `Form` and `Files`, with defaults. Update `HttpRequestModelTests`.
- [x] T005 `HttpEndpointRequestModelReader`: bounded bytes, multipart and url-encoded parsing, malformed → 400 result.
  Tests in `extensions/Http/tests/Activities/Tests`.
- [x] T006 Add the four limit inputs on `HttpEndpoint`. Carry them in `HttpEndpointStimulusOptions` and
  `MergedHttpEndpointOptions`, with the metadata keys in `HttpEndpointRouting`. Test the round-trip and the merge.
- [x] T007 `HttpEndpointUploadLimits`: Elsa 3's order, statuses and messages. Call it from `HttpEndpointMiddleware`,
  and `HttpTestRunIngressMiddleware`; `StandaloneHttpTriggerMiddleware` keeps refusing multipart with 400 (D5).
  Middleware tests: no dispatch on rejection, claimant and resume-only.
- [x] T008 `HttpEndpointResult`: the `Files`/`File` outputs, and form-field `ParsedContent` in `HttpEndpoint`. Test it.
- [x] T009 Integration test: a workflow captures `Files` into a `File[]` variable, suspends at a mid-flow endpoint,
  resumes on a second request and reads the bytes (US1 #5; `HttpFormFilesTests`, through the converter).

## Phase 3: JavaScript (US1)

- [x] T010 Add the five names to `JavaScriptBuiltInFunctions`.
  - `JavaScriptByteFunctions` installs them in the Jint engine setup.
  - Add tooling declarations if `JavaScriptExpressionToolingProvider` lists the built-ins.
- [x] T011 Typed-array guard on the engine's stringify paths. `PlainJson` rejects typed arrays.
- [x] T012 Jint tests:
  - each function, including argument errors;
  - the guard, through a result, a variable write and a host-function argument;
  - in-script `JSON.stringify` stays unaffected.

## Phase 4: Converter (US3)

- [x] T013 `Elsa3VariableMapper`: FormFile types become `File`; `Stream` and `Byte[]` get the new guidance. Re-split
  the tests in `Elsa3VariableStartingValueTests`.
- [x] T014 `Elsa3ScriptValueKinds` and a `JavaScriptDotNetValueKind.File`, with analyzer rules (allowed reads, refused
  calls). Analyzer tests.
- [x] T015 HttpEndpoint map entry: carry the limits and the `Files`/`File` outputs; drop `FormPostNotParsed`. Update the
  map coverage and projection tests.
- [x] T016 `Elsa3ExpressionRewriter`:
  - rewrite the `streamToBytes`/`streamToBase64` idiom;
  - refuse other `openReadStream` uses;
  - un-refuse the `bytes*` helpers.

  Update the host-function tests (`Elsa3JavaScriptHostFunctionTests`).
- [x] T017 End to end in `extensions/Elsa3/tests/Activities/Design/Import/Integration/Tests`:
  - Fixture `http-form-files.json` holds the form-files endpoint, set-variable and response nodes from the original
    `http-endpoints.json`, unchanged.
  - Import, publish, then post the suite's two files.
  - Assert `202`, `count` 2, and the names and contents.
- [x] T018 Check the whole original `http-endpoints.json` (S-15 branch). Confirm that no file, stream or byte-helper
  diagnostic remains; the other two are tracked elsewhere.

## Phase 5: Docs and close-out

- [x] T019 Update the docs: the converter README, spec 1223 contract C3/C4, spec 247 conversion contract, spec 236
  member map, spec 264 starting-value contract, and the HTTP `EXTENSION_POINTS.md`.
- [x] T020 Regenerate fixtures and goldens the model change moves (pre-stable rule).
- [x] T021 Run the affected test projects: Primitives, Expressions/Jint, Http activities and integration, Elsa3 mapping,
  migration and import integration.
- [x] T022 Set spec Status to Implemented. Update the PR description, then run the review loop until clean, mark the PR
  ready, and tell S-15 the PR number.

## Phase 6: Approval change (coordinator, 2026-11-29)

- [x] T023 Project a stored File without `content` in the script value bridge; keep the full JSON as the write origin and
  compare a value holding a file with its projection; `fileToBytes` reads bytes through `IScriptValueEvaluation.TryGetFileContent`.
- [x] T024 Write a changed file back with its stored content; refuse setting `content` and writing a script-built stored
  file shape; `WorkflowFile` members are `[JsonRequired]`, so the projection fails a `File` variable's type check.
- [x] T025 Converter: `ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE` when an endpoint that takes files has a limit above 1 MiB.
- [x] T026 Tests: Jint projection and input-expression tests, Primitives shape tests, converter warning tests, end-to-end rerun.
