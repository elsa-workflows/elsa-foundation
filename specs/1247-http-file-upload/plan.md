# Implementation Plan: HttpEndpoint file upload and the Elsa 3 file variables

**Branch**: `agent/claude/3052-form-files` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

## Summary

Four slices, in dependency order:

1. **Core `File` kind.** Add a `WorkflowFile` record in `Elsa.Primitives` with the bare alias `File`, and list it in the
   built-in variable types. Values stay JSON, stored by `elsa.json`.
2. **HTTP ingress.** The request model gains `Form` and `Files`. The bounded reader parses form content. The four upload
   limits travel as endpoint options, and every ingress checks them before dispatch. HttpEndpoint gets the `Files` and
   `File` outputs and form-field `ParsedContent`.
3. **JavaScript.** Five engine built-ins work on real `Uint8Array`s: `fileToBytes` and the four `bytes*` helpers. A
   guard stops a typed array from leaving a script.
4. **Converter.** Map the Elsa 3 types, carry the HttpEndpoint members, rewrite the stream idiom, refuse the remaining
   stream and member uses, and update the docs and the contracts this spec supersedes.

## Technical Context

**Language/Version**: C# / .NET (repository default)
**Primary Dependencies**: ASP.NET Core shared framework (`Microsoft.AspNetCore.WebUtilities` `MultipartReader`,
`FormReader`, `HeaderUtilities`), Jint 4.9.1
**Testing**: xunit only
**Project Type**: modular framework. HTTP activities stay in `extensions/Http/src/Activities`, with no Design/Runtime
split for the activity packages.
**Constraints**: durable values are JSON (ADR 0091), there are no live .NET objects in scripts (ADR 0046 V10), and
pre-stable means no shims.

## Constitution Check

- **Patterns.** No new pattern kind:
  - a primitive descriptor is added to an existing provider;
  - a persisted model gains members;
  - endpoint options gain fields on the existing metadata codec;
  - the engine's built-in set gains members;
  - converter data and rules change.
- **Extension points.** No new contract.
  - `HttpRequestModel` (public) gains `Form` and `Files`, and its JSON constructor gains two optional parameters.
  - `HttpEndpointResult` gains `Files` and `File`.
  - `HttpEndpointStimulusOptions` and `MergedHttpEndpointOptions` gain the limits.
  - Update `extensions/Http/src/Activities/EXTENSION_POINTS.md` if it lists the model.
  - Add `JavaScriptBuiltInFunctions` names to the PublicAPI file where the project has one.
- **ADRs.** None: ADR 0046 *Kinds* already covers this (see the spec, *Assumptions*).

## Design

### 1. `File` kind (FR-001)

- `essentials/src/Primitives/Primitives/Models/WorkflowFile.cs`: a record `WorkflowFile(string Name, string FileName,
  string ContentType, long Length, string Content)`. It serializes camelCase through the baseline, and factory
  `FromBytes(name, fileName, contentType, ReadOnlySpan<byte>)` strips directory parts and defaults the content type.
- `TypeAliasConvention`: map `Elsa.Primitives.Models.WorkflowFile` to the bare alias `File`, which reserves it.
- `DefaultVariableTypeDescriptorProvider`: add `Descriptor("File", typeof(WorkflowFile), "File", "json", true)`. Studio
  shows it as JSON.
- `ValueRepresentationDefaults`: `File` stays `TypedValue`. It is durable and inline.

### 2. HTTP ingress (FR-002 to FR-006)

- **Model.** `HttpRequestModel` gets `Form` (`IReadOnlyDictionary<string, IReadOnlyList<string>>?`) and `Files`
  (`IReadOnlyList<WorkflowFile>?`), null and off the wire when empty, so existing stored requests are unchanged. For multipart, `Body` is `null`. For url-encoded, `Body`
  keeps the text and `Form` holds the parsed fields.
- **Reader.** `HttpEndpointRequestModelReader` keeps its bounded byte read but returns the bytes. For
  `multipart/form-data` it uses `MultipartReader` over the buffer, with the boundary taken from the content type. File
  parts become `WorkflowFile`s and the other parts become fields. For url-encoded it uses `FormReader`. Otherwise
  `Body` is UTF-8 text, as today. A malformed multipart body gives a distinct result that answers `400`. The reader
  reports file-limit violations through a small result type, so each ingress maps them to `413`/`415`.
- **Limits.** `HttpEndpoint` gains four inputs: `FileSizeLimit` (`long?`), `AllowedFileExtensions`,
  `BlockedFileExtensions` and `AllowedMimeTypes` (`ICollection<string>?`). Each has
  `RefusesSecretBinding(FixedAtPublish)`.
  - `HttpEndpointStimulusOptions` adds them. Its `ToMetadata`/`FromMetadata` use the keys `http:fileSizeLimit` and
    `http:allowedFileExtensions` / `http:blockedFileExtensions` / `http:allowedMimeTypes`, each a JSON string array.
  - `MergeForResume` takes the minimum size, the union of blocked extensions, and a list of allowed sets that must all
    pass, so the merge fails closed. `HttpEndpointUploadRefusalWriter` writes the refusal.
  - `HttpEndpointUploadLimits` holds the checks: size, allowed extensions, blocked extensions, MIME, in that order, with
    Elsa 3's messages.
  - The production middleware and the test-run ingress call it. A standalone trigger delivers only the parsed body,
    so it keeps refusing a multipart request with `400`.
- **Activity.** `HttpEndpointResult` adds `[Output(Key = "Files", Path = "files")] IReadOnlyList<WorkflowFile> Files` and
  `[Output(Key = "File", Path = "file", IsRequired = false)] WorkflowFile? File`. `DeriveParsedContent` returns the
  `Form` object for form content types: a string for one value, an array for several. Otherwise it uses the body parser,
  as today.

### 3. JavaScript (FR-007, FR-008)

- `JavaScriptBuiltInFunctions` gains `FileToBytes`, `BytesToString`, `BytesFromString`, `BytesToBase64` and
  `BytesFromBase64` in `Names`, so they are reserved, known to the analyzers, and shown in tooling.
- `JavaScriptByteFunctions` (Jint, internal) installs them as non-writable globals with `ClrFunction`s that work on
  `JsValue`:
  - `fileToBytes` checks that its argument is an object with string `content`, `fileName` and `contentType`, then
    decodes `content` into a new `Uint8Array`.
  - The `bytes*` helpers accept a `Uint8Array` or an array of integers 0–255.
  - Errors are `TypeError`s that name the function.
  - They are not `JavaScriptHostFunctionDeclaration`s, because those cross as JSON.
- **Guard.** Every intrinsic `JSON.stringify` the engine runs for results, writes and arguments
  (`JintResultMaterializer.Stringify` callers and `PlainJson` fallbacks) passes a replacer. The replacer throws when
  `ArrayBuffer.isView(value)`, with the message from FR-008. `PlainJson.TryStringify` must not accept typed arrays as
  plain values. A script's own `JSON.stringify` is unaffected.

- **Projection (FR-007a, approval change).** `CopyComparePatchValueBridge` recognizes a stored file by its exact shape on
  entry and builds it without `content`.
  - The full JSON stays the write origin (`_origins`), and each value holding a file is compared with its projection
    (`_comparisons`), so an unchanged file list is unchanged.
  - Every file the script read leaves through a marker: unchanged, it gets the stored JSON; changed, it gets the members
    as held plus the stored `content`.
  - Setting `content` is a `TypeError`, and a stored-shape object reaching the writer is refused as script-built.
  - `fileToBytes` reads bytes through `IScriptValueEvaluation.TryGetFileContent` (object identity).
  - `WorkflowFile` members are `[JsonRequired]`.

### 4. Converter (FR-009 to FR-013)

- `Elsa3VariableMapper`:
  - `FormFile`/`IFormFile` (also in arrays, lists and generics) resolve to `File`. A starting value is still refused.
  - `Stream` and `Byte[]` keep the refusal, with new guidance.
- `Elsa3ScriptValueKinds`:
  - FormFile types classify as a new `File` kind.
  - A FormFile array classifies as `Collection`, so `length`, indexing and array methods convert.
  - `JavaScriptDotNetValueKind` gains `File`: reading `name`, `fileName`, `contentType`, `length` or `content` is
    allowed, and every call or other member is refused (`VF-IMP-012`).
- `Elsa3BuiltInActivityMap` HttpEndpoint:
  - `Carry` the four limit inputs.
  - `CarryOutput("Files","Files")` and `CarryOutput("File","File")`.
  - Drop the `FormPostNotParsed` warning on `ParsedContent` and delete the code.
  - The `UnsupportedOutcome` rows stay.
- `Elsa3ExpressionRewriter`:
  - Before the replaced-globals step, `streamToBytes(<e>.openReadStream())` becomes `fileToBytes(<e>)` and
    `streamToBase64(...)` becomes `bytesToBase64(fileToBytes(<e>))`. The inner receiver is visited as usual.
  - Any other `<e>.openReadStream` gives `VF-IMP-012` with a message naming the supported form.
  - Remove the four `bytes*` entries from `RefusedHostFunctions`. `Elsa3JavaScriptNames.Elsa4BuiltIns` includes them.
- **Docs.** Update these:
  - `extensions/Elsa3/src/Mapping/README.md`
  - `specs/1223-expression-capabilities/contracts/host-functions.md` (C3, C4)
  - `specs/247-elsa3-js-host-functions/contracts/javascript-conversion.md`
  - `specs/236-elsa3-activity-map/member-map.md` (HttpEndpoint rows)
  - `specs/264.../contracts/variable-starting-values.md` (resource rows)

## Test plan

| Area | Project | Tests |
|---|---|---|
| File kind | `essentials/tests/Primitives/Tests` | alias `File`, JSON shape, factory strips paths and defaults the content type |
| Reader | `extensions/Http/tests/Activities/Tests` | multipart files and fields, url-encoded fields, malformed multipart → 400, path stripping, empty file, duplicate field names |
| Limits | same | each rule's status and message, Elsa 3 order, no dispatch on rejection, options metadata round-trip, resume merge |
| Activity | same | `Files`/`File`/`ParsedContent` from a model; integration: an Elsa 4 workflow posts two files, suspends, resumes and reads them |
| JavaScript | `essentials/tests/Expressions/JavaScript/Jint/Tests` | each built-in, argument errors, typed array leaving through result, variable write or host-function argument fails, in-script `JSON.stringify` unaffected |
| Converter | `extensions/Elsa3/tests/Mapping/Tests` | variable mapping (17 type names re-split), HttpEndpoint members, idiom rewrite, other `openReadStream`/members refused, `bytes*` kept |
| End to end | `extensions/Elsa3/tests/Activities/Design/Import/Integration/Tests` | the form-files endpoint from the original `http-endpoints.json` imported, published, posted with the suite's two files, response asserted as the suite does |

## Risks

- `MultipartReader` over an in-memory buffer must not buffer again to disk. The bytes are already bounded, so use a
  `MemoryStream` over the buffer with the reader's body-length limit set to the cap.
- Changing the stimulus payload shape changes stored fixtures and hashes. Pre-stable rule: regenerate them in place.
