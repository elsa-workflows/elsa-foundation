# Feature Specification: HttpEndpoint file upload and the Elsa 3 file variables

**Feature Branch**: `agent/claude/3052-form-files`

**Created**: 2026-11-29

**Status**: Implemented — approved by the coordinator 2026-11-29 with the D3 change: a script does not see `content`

**GA scope reaffirmed on 2026-12-18** ([#6783](https://github.com/elsa-workflows/elsa-foundation/issues/6783)):
keep bounded inline File values for 4.0. External storage is a later change. The HTTP module owns the aggregate body
bound and per-file validation. The configured host maximum and an authored `RequestSizeLimit` both apply, with the
lower as the effective aggregate limit and the existing 1 MiB host default. The encoded workflow message has a
separate durable bound, so an increased ingress setting does not guarantee that the resulting inline payload fits.

**Input**: Issue #3194 (Elsa 3 resource variables) and the "HttpEndpoint file upload" row of #1152 (formerly #1116),
part of initiative #3052. The S-15 JTest run (#5662) cannot pass `http/form-files-tests.json` because the converter
refuses the definition's file reads; the coordinator wants Elsa 4 to support the pattern instead of dropping it from the
test copy.

## Problem

The Elsa 3 JTest definition `http-endpoints.json` (S-15 corpus, branch `agent/claude/3052-s15-jtest-impl`) has an
endpoint `qa/http-endpoints/form-files`:

1. **HTTP Endpoint** (`POST`) captures its `Files` output into the variable `FormFiles`, declared `FormFile[]`.
2. **Set Variable** runs this script and stores the result in `ParsedFormFiles`:

   ```js
   const formFiles = getFormFiles();
   var result = [];
   for (var i = 0; i < formFiles.length; i++) {
       const formFile = formFiles[i];
       const bytes = streamToBytes(formFile.openReadStream());
       const content = bytesToString(bytes);
       result[i] = { name: formFile.name, content: content };
   }
   return result;
   ```

3. **Write HTTP Response** returns `{ parsedFormFiles: getParsedFormFiles(), count: getParsedFormFiles().length }`
   with status `202`.

The suite posts two files as `multipart/form-data` (`mock-data-xml`, an XML file, and `mock-data-txt`, a text file)
and asserts `count` 2 and each file's form name and text content.

Elsa 4 cannot run this, for four reasons:

| Gap | Today |
|---|---|
| HttpEndpoint has no file upload | The middleware reads the body as UTF-8 text, so a multipart body is mangled. There is no `Files` or `File` output and no size, extension or MIME limit. The body parser gives `null` for form content, so `ParsedContent` has no form fields either (`ELS3-BEHAVIOUR-FORM-POST-NOT-PARSED`). |
| No value kind holds a file | The converter refuses a `FormFile`, `IFormFile`, `Stream` or `byte[]` variable with `ELS3-ACTIVITY-VARIABLE-VALUE-UNCONVERTIBLE` (#3194), and a captured `Files`/`File` output with `ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE`. |
| Scripts cannot read bytes | Elsa 4 refuses `streamToBytes`, `bytesToString` and the other byte helpers (spec 1223 FR-013): "binary data is not a JSON value". |
| `formFile.openReadStream()` is a .NET call | The S-1 analyzer refuses it with `VF-IMP-012`: Elsa 4 scripts see no live .NET objects (ADR 0046 V10). |

S-15's adjusted copy therefore removes the variable and the capture and makes the script `return [];`, so the suite
fails. Real migrations that accept uploads hit the same wall.

## What is already decided

ADR 0046's amendment (A-1, *Kinds*) settles the model: "Files and large content are a reference the activity opens as
a transient resource for one attempt (V7): storage profile, locator, name, content type and size. A script sees the
reference, never the bytes. Small binary content may be inline as base64. This is the model for Elsa 3 resource
variables (`FormFile`, `Stream`, `byte[]`)." It also says core needs are met by "registered functions that exchange
plain values, for example a function that reads the bytes of an uploaded file from an activity's output and returns
them as bytes", and that live .NET objects stay out of scripts. The 2026-11-12 meeting framed this item as file ingress,
not proxies, with a host function reading the file's bytes. The triage of #3194 (2026-11-09) put the resource
variables under this amendment.

This specification decides the four open questions inside that frame.

## Decisions

### D1. A file is a durable JSON value with its bytes inline, bounded by the request size limit

Elsa 4 gets a core value kind **`File`**. A file value is a JSON object:

```json
{
  "name": "mock-data-xml",
  "fileName": "mock-data.xml",
  "contentType": "application/xml",
  "length": 128,
  "content": "PD94bWwgdmVyc2lvbj0iMS4wIi..."
}
```

| Member | Meaning |
|---|---|
| `name` | The form field name the file was posted under. |
| `fileName` | The file name the client sent, without any directory part. |
| `contentType` | The media type the client sent; `application/octet-stream` when it sent none. |
| `length` | The size in bytes. |
| `content` | The bytes, standard Base64. |

The member names are the camelCase names of Elsa 3's `IFormFile` members (`Name`, `FileName`, `ContentType`,
`Length`), so an Elsa 3 script that reads `formFile.name` reads the same value in Elsa 4 without a rewrite.

**Why inline and not a stored blob reference.** The options:

| | Inline bytes (chosen) | Blob reference (storage profile + locator) |
|---|---|---|
| Where the bytes live | In the value, as Base64, wherever the value is stored | In a blob store; the value holds a locator |
| What exists today | The HTTP request already becomes durable state: the middleware reads the body bounded by `MaxRequestBodyBytes` (1 MiB by default) or the endpoint's `RequestSizeLimit`, because "the payload becomes durable state on the instance" | No blob store. `IExternalPayloadStore` has no production implementation; a store needs retention, deletion with the instance, and access rules |
| Persistence and resume | Free: the value is JSON like every other value | Needs the store's lifecycle tied to instance retention and replay |
| Size | Bounded by the request size limit; Base64 adds a third | Unbounded |

A file can only reach a workflow through a request that already passed the size limit, so inline bytes stay small by
construction, which is the case ADR 0046 allows ("small binary content may be inline as base64"). Large files need the
reference form; that is a later, additive step (see *Out of scope*). Scripts read bytes only through functions (D3),
so adding a storage profile later changes no script: the function resolves the locator instead of decoding `content`.

### D2. It survives persistence and resume as any JSON value does

A file value is stored, snapshotted, journalled and restored like any other JSON value: in the request stimulus, in the
HttpEndpoint result, in a variable, in an output capture. Nothing is live, so nothing is lost at a suspend, a resume
or a retry (V7). It keeps the protection policy of where it is stored; nothing about secrets changes.

### D3. Scripts see a file without its bytes, and read bytes through built-in functions

ADR 0046 (*Kinds*): "A script sees the reference, never the bytes." Inline Base64 is a storage form only. So the JSON
script profile projects a file without `content`: a script reading the value above sees

```json
{ "name": "mock-data-xml", "fileName": "mock-data.xml", "contentType": "application/xml", "length": 128 }
```

- **Which values are files.** Values enter a script as JSON, without their declared type, so the bridge recognizes a
  file by its exact stored shape: a JSON object whose members are exactly `name`, `fileName`, `contentType` (strings),
  `length` (a number) and `content` (a string). The shape is the `File` kind's own; a user's object with these five
  members and no others is treated as a file.
- **Writing one back.** A file the script read keeps its stored bytes when it leaves the script: written back
  unchanged, or with another member changed (`f.name = "x"`), it is written with its stored `content`, inside a list
  or object too. A changed file must stay a file: when it leaves the script, a file the script added or removed a
  member of, cleared (`undefined`), or whose `name`, `fileName` or `contentType` is no longer text or `length` no longer
  a finite number, fails the evaluation, as does one whose `content` the script set. Otherwise its bytes would leave as
  plain JSON a later script could read. A script copies what it needs into a new object instead.
- **Budgets.** The script input and result size limits count what the script holds: a file's stored `content` is not
  counted when it enters, nor when the bridge puts it back on the way out, so any file the request size limit accepts
  can be read and written by a script.
- **Building one.** A script cannot create a file. Writing an object with the stored file shape that the script did
  not read as a file fails the evaluation; an object of the projected shape (no `content`) written to a `File`
  variable fails its type check. Files come from activity outputs (HttpEndpoint `Files` and `File` here). A
  registered function that produces files is a later addition; it would return the stored shape, which enters the
  script projected like any other file.
- **Host functions.** A file passed to a host function arrives as the script sees it, without `content`. So does a
  copy made with `deepClone`, a host function: the copy is plain JSON without bytes, not a file. An argument holding
  the stored file shape is one the script built, so the call fails: a function cannot turn it into a file.

Bytes come from built-in functions, available in input bindings and in Run JavaScript alike (spec 1223 C1):

| Function | Behaviour |
|---|---|
| `fileToBytes(file)` | The file's bytes as a `Uint8Array`. `file` is a file the script read (or an item of one it read); anything else, a script-built object included, fails the evaluation with a message naming the function. |
| `bytesToString(bytes)` | UTF-8 decode, as Elsa 3. |
| `bytesFromString(text)` | UTF-8 encode, as Elsa 3. |
| `bytesToBase64(bytes)` | Standard Base64, as Elsa 3. |
| `bytesFromBase64(text)` | Standard Base64 decode, as Elsa 3; invalid text fails the evaluation. |

`bytes` arguments accept a `Uint8Array` or an array of integers 0–255. Byte arrays live only inside the script: a
`Uint8Array` that leaves the script (as its result, a variable write, an output or a function argument other than
these four) fails the evaluation with a message to use `bytesToBase64` or `bytesToString` first. Durable values stay
JSON.

This supersedes spec 1223 FR-013 and its host-functions contract C4 for the four `bytes*` helpers. `streamToBytes`
and `streamToBase64` stay unavailable: Elsa 4 has no streams in scripts (D4 converts their one Elsa 3 use).

### D4. The converter maps `FormFile` to `File` and rewrites the stream idiom

| Elsa 3 | Elsa 4 |
|---|---|
| Variable `FormFile`, `IFormFile` (any namespace) | `File` |
| `FormFile[]`, `List<IFormFile>`, `isArray` | `File` array or list |
| A starting value on such a variable | Refused, as today (`ELS3-ACTIVITY-VARIABLE-VALUE-UNCONVERTIBLE`): Elsa 3 had no way to write a file literal |
| HttpEndpoint `Files` | `Files` |
| HttpEndpoint `File` | `File` |
| HttpEndpoint `FileSizeLimit`, `AllowedFileExtensions`, `BlockedFileExtensions`, `AllowedMimeTypes` | The same inputs |
| `streamToBytes(f.openReadStream())`, `f` a file | `fileToBytes(f)` |
| `streamToBase64(f.openReadStream())`, `f` a file | `bytesToBase64(fileToBytes(f))` |
| `f.name`, `f.fileName`, `f.contentType`, `f.length` | Unchanged |
| `bytesToString`, `bytesFromString`, `bytesToBase64`, `bytesFromBase64` | Unchanged (now Elsa 4 built-ins) |

The rewrite matches the call shape, whatever the receiver `f` is. In an Elsa 3 script only an uploaded file had an
`openReadStream()` member (a `Stream` variable is refused before its scripts are read), and the converter cannot
always trace `f` (the corpus reads it as `formFiles[i]` in a loop). If `f` is not a file at run time, `fileToBytes`
fails with a message naming it, which is what Elsa 3 did when the member was missing.

Refused:

- `openReadStream()` anywhere else, for example `const s = f.openReadStream(); streamToBytes(s)`: `VF-IMP-012`;
- a `streamToBytes`/`streamToBase64` call whose argument is not `<expression>.openReadStream()` (or whose receiver is a
  comma expression): `ELS3-JS-HOST-FUNCTION-MISSING`, as today, so a host that rebuilt the function still takes it over;
- `VF-IMP-012` for another `IFormFile` member on a value the converter knows is a file (a variable of that type, or a
  `const`/`let` alias of one): `headers`, `contentDisposition`, `copyTo(...)`, `openReadStream` read without a call. An
  uncaptured activity output read in a script carries no Elsa 3 type in the converter today, for any type; such a read
  of an unknown member reads `undefined`.

A `File` array is a JSON array, so `formFiles.length`, `formFiles[i]` and the array methods work as on any array.

**`Stream` and `byte[]` stay refused, with new guidance.** A `Stream` is a live resource: it cannot be durable (V7),
and Elsa 3 could not persist one either. Elsa 4 has no bytes kind, and adding one would be a new persisted value kind
for a type the corpus does not use. Both refusals keep `ELS3-ACTIVITY-VARIABLE-VALUE-UNCONVERTIBLE` and now give
guidance the Elsa 3 author can follow in Elsa 3: keep an uploaded file in a `FormFile` variable, or store bytes as
Base64 text in a `String` variable with `bytesToBase64` (both convert).

### D5. HttpEndpoint accepts uploads and checks them before the workflow sees them

- **Reading.** For `multipart/form-data`, the middleware parses the bounded body it already reads: each file part
  becomes a file value, each other part a form field. The raw multipart body is not kept (`Body` is `null`), so
  the bytes are stored once. The request model gains `Form` (field name → values) and `Files` (file values, in
  request order); both stay off the wire when empty, so a request without form content is stored exactly as before.
  For `application/x-www-form-urlencoded`, `Body` keeps the text and `Form` gains the fields.
- **Outputs.** HttpEndpoint gains `Files` (list of `File`, empty when none) and `File` (the first file, or `null`).
  The `Request` output holds the request without its files, so the stored result carries the bytes in `Files` (and the
  first file again in `File`), not a third time.
  For form content (`multipart/form-data` and `application/x-www-form-urlencoded`), `ParsedContent` is an object of
  the form fields: a single value as a string, several as an array of strings, `{}` when there are none, as Elsa 3 did. That retires
  `ELS3-BEHAVIOUR-FORM-POST-NOT-PARSED`.
- **Limits.** `FileSizeLimit` (bytes, per file), `AllowedFileExtensions`, `BlockedFileExtensions` and
  `AllowedMimeTypes` are fixed at publish, like `RequestSizeLimit`, and travel with the endpoint options. The
  middleware checks them before dispatch, in Elsa 3's order: size, allowed extensions, blocked extensions, MIME types.
  A failure answers as Elsa 3 did when the outcome was not exposed: `413` with `{"message":"The maximum file size
  allowed is N bytes."}`, or `415` with the matching Elsa 3 message. No workflow starts or resumes. Extensions compare
  case-insensitively, including the dot (`.xml`); MIME types compare case-insensitively.
- **Ingresses.** The HttpEndpoint middleware and the test-run ingress read uploads and check the limits. A standalone
  HTTP trigger delivers the parsed body only, so it keeps refusing a multipart request with `400`, as today.
- **Outcomes.** Elsa 3's `File too large`, `Invalid file extension` and `Invalid file MIME type` outcomes stay out of
  scope: they belong to the "HttpEndpoint outcome ports" row of #1152 (#1115). The converter keeps refusing an Elsa 3
  endpoint that exposes one.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - An Elsa 4 workflow receives uploaded files (Priority: P1)

A workflow author builds an HTTP endpoint that accepts files, stores them in a `File[]` variable and reads their text
in a script.

**Why this priority**: Without it nothing else in this specification has a file to work with.

**Independent Test**: Publish an Elsa 4 workflow with an HttpEndpoint whose `Files` output is captured into a `File[]`
variable, post two files as multipart, and read the response a script builds from `fileToBytes` and `bytesToString`.

**Acceptance Scenarios**:

1. **Given** an endpoint capturing `Files`, **When** a client posts two files, **Then** the variable holds two file
   values in request order with the posted names, file names, content types, lengths and bytes.
2. **Given** the same endpoint, **When** a script returns `bytesToString(fileToBytes(f))` for each file, **Then** the
   response holds each file's exact text.
3. **Given** a multipart post with text fields as well, **When** the workflow reads `ParsedContent`, **Then** it holds
   the fields; the files are not in `ParsedContent`.
4. **Given** a request without files, **When** the workflow reads `Files` and `File`, **Then** they are an empty list
   and `null`.
5. **Given** a workflow that suspends after the endpoint, **When** it resumes, **Then** the file variable still holds
   the same bytes.

---

### User Story 2 - Uploads outside the endpoint's limits are rejected (Priority: P2)

An author limits file size, extensions or MIME types.

**Why this priority**: Accepting files without limits is unsafe; Elsa 3 users rely on these inputs.

**Independent Test**: Post a file that breaks each limit and check the status, the message and that no instance started.

**Acceptance Scenarios**:

1. **Given** `FileSizeLimit` 10, **When** a 20-byte file is posted, **Then** the response is `413` with Elsa 3's
   message and no workflow instance starts.
2. **Given** `AllowedFileExtensions` `[".txt"]`, **When** `a.xml` is posted, **Then** the response is `415`.
3. **Given** `BlockedFileExtensions` `[".exe"]`, **When** `A.EXE` is posted, **Then** the response is `415`.
4. **Given** `AllowedMimeTypes` `["text/plain"]`, **When** an `application/xml` file is posted, **Then** the response is `415`.
5. **Given** a body over the request size limit, **When** it is posted, **Then** the response is `413`, as today.

---

### User Story 3 - The Elsa 3 form-files workflow converts and runs (Priority: P1)

A migrator converts `http-endpoints.json` unchanged.

**Why this priority**: It is the acceptance gate for S-15 and the pattern real migrations hit.

**Independent Test**: Convert the original `http-endpoints.json`, publish it, post the suite's two files and assert the
suite's response.

**Acceptance Scenarios**:

1. **Given** the original definition, **When** it is converted, **Then** `FormFiles` is a `File` array, the `files`
   capture targets `Files`, the script reads `fileToBytes(formFile)`, and no diagnostic refers to the file reads.
2. **Given** the converted, published workflow, **When** the suite's request is posted, **Then** the response is `202`
   with `count` 2 and each file's name and content, as `http/form-files-tests.json` asserts.
3. **Given** an Elsa 3 script that calls `formFile.copyTo(...)` or passes `formFile.openReadStream()` anywhere but
   `streamToBytes`/`streamToBase64`, **When** it is converted, **Then** it is refused with `VF-IMP-012`.
4. **Given** a `Stream` or `byte[]` variable, **When** it is converted, **Then** it is refused with the new guidance.
5. **Given** an endpoint with `FileSizeLimit` and extension lists, **When** it is converted, **Then** the inputs carry
   over and are enforced.

### Edge Cases

- A part whose file name is empty (`filename=""`): a form field with an empty value, not a file, as ASP.NET's form
  reader, and so Elsa 3's `Files`, treats it.
- A file part without a content type: `contentType` is `application/octet-stream`.
- Two files under the same field name: both appear, in order.
- A client file name with a path (`C:\x\a.txt`): only `a.txt` is kept.
- An empty file (0 bytes): `length` 0, `content` `""`.
- A malformed multipart body: `400`, no workflow starts.
- `fileToBytes` on `null` or a non-file: the evaluation fails naming `fileToBytes`.
- A resumed mid-flow endpoint enforces the same limits from the bookmark's options as a start does.
- Elsa 3 left a started instance behind when it rejected an upload; Elsa 4 rejects before any instance exists.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Elsa 4 MUST provide a core value kind `File` whose value is the JSON object of D1, selectable for
  variables in single, array and list form.
- **FR-002**: The HttpEndpoint middleware MUST parse a `multipart/form-data` body, within the existing request size
  limit, into form fields and file values; it MUST NOT keep the raw multipart body.
- **FR-003**: HttpEndpoint MUST expose `Files` (list of `File`, empty when none) and `File` (the first file or `null`).
- **FR-004**: For form content, `ParsedContent` MUST be the object of form fields (string for one value, array of
  strings for several).
- **FR-005**: HttpEndpoint MUST offer `FileSizeLimit`, `AllowedFileExtensions`, `BlockedFileExtensions` and
  `AllowedMimeTypes`, fixed at publish, enforced before dispatch in Elsa 3's order with Elsa 3's status codes and
  messages; a rejected request MUST NOT start or resume a workflow.
- **FR-006**: File values MUST survive persistence, suspension and resumption unchanged.
- **FR-007**: Scripts MUST have `fileToBytes`, `bytesToString`, `bytesFromString`, `bytesToBase64` and
  `bytesFromBase64` as built-ins with the behaviour of D3.
- **FR-007a**: A script MUST NOT see a file's `content`: the JSON script profile projects a file as `name`,
  `fileName`, `contentType` and `length`. A file the script read MUST keep its stored `content` when written back,
  changed or not; setting `content` on it, or writing a script-built object of the stored file shape, MUST fail the
  evaluation, and `fileToBytes` MUST accept only files the script read.
- **FR-008**: A `Uint8Array` leaving a script MUST fail the evaluation with a message naming `bytesToBase64` and
  `bytesToString`.
- **FR-009**: The converter MUST map `FormFile`/`IFormFile` variables (single, array, list) to `File`, and carry the
  HttpEndpoint `Files`, `File` and the four limit inputs.
- **FR-010**: The converter MUST rewrite `streamToBytes(f.openReadStream())` and `streamToBase64(f.openReadStream())`
  whatever `f` is (D4), keep the `bytes*` helpers, refuse every other `openReadStream()` use and any other `IFormFile`
  member of a known file with `VF-IMP-012`, and keep refusing other `streamToBytes`/`streamToBase64` calls as today.
- **FR-011**: The converter MUST keep refusing `Stream` and `byte[]` variables, with guidance an Elsa 3 author can
  follow in Elsa 3.
- **FR-012**: The converter MUST stop emitting `ELS3-BEHAVIOUR-FORM-POST-NOT-PARSED`.
- **FR-012a**: The converter MUST warn with `ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE`, never lowering the limit, when an
  endpoint that takes files has a `RequestSizeLimit` or `FileSizeLimit` above 1 MiB.
- **FR-013**: The converter documentation (`extensions/Elsa3/src/Mapping/README.md`), spec 1223's host-functions
  contract and spec 247's conversion contract MUST describe the new rules.

### Key Entities

- **File value**: the D1 JSON object; durable; bytes inline as Base64.
- **HTTP request model**: gains `Form` and `Files`; `Body` is `null` for multipart.
- **Endpoint options**: gain the four upload limits, carried like `RequestSizeLimit`.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The original `http-endpoints.json` converts with zero diagnostics about files, streams or byte helpers.
- **SC-002**: The `http/form-files-tests.json` suite passes against the converted workflow on Elsa 4.
- **SC-003**: Each of the four limits rejects a violating upload with Elsa 3's status code and starts no instance,
  proven by tests.
- **SC-004**: A file read after a suspend and resume equals the uploaded bytes, proven by a test.
- **SC-005**: Tests prove a script sees no `content`, a file written back keeps its bytes, and a script-built file is
  refused.

### D6. Forward path: a stored blob reference

Because a script never sees `content`, a later storage profile can replace the inline bytes with a reference (store,
locator, retention tied to the instance) without changing what scripts see: the stored shape gains the reference
instead of `content`, the bridge projects the same four members, and `fileToBytes` resolves the reference. That spec
also lifts the inline bound below.

### D7. Elsa 3 size limits above the inline bound

Elsa 4 holds an uploaded file inline in workflow state, bounded by the endpoint's request size limit; its default
inline bound is the HTTP endpoint's default maximum request body, 1 MiB. The converter carries an Elsa 3 endpoint's
`RequestSizeLimit` and `FileSizeLimit` unchanged; it never lowers them. When the endpoint takes files (it captures
`Files` or `File`, or sets a file limit) and either limit is above 1 MiB, the converter warns with
`ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE`: such uploads become that much durable workflow state. The guidance: lower the
limit in the Elsa 3 workflow if uploads can be smaller, or accept the larger state until blob storage (D6) exists.
Elsa 4 bounds every request by `RequestSizeLimit`, or the host's default of 1 MiB without one, so a `FileSizeLimit`
above that bound is warned with the same code: files that large are refused with 413 and cannot arrive. The guidance:
set `RequestSizeLimit` to at least the largest upload accepted, or lower `FileSizeLimit`.

## Out of scope

- A blob storage profile for file values (ADR 0046's reference form: store, locator, retention). It is additive (D6):
  scripts already see no `content`, so only storage and `fileToBytes` change.
- A registered function that produces files from a script.
- HttpEndpoint outcome ports for the upload limits (#1115, its own #1152 row).
- A bytes value kind, and `Stream` in any form.
- Activities that produce files other than HttpEndpoint (for example a downloaded file from Send HTTP Request), and
  sending a file in a response.
- Studio editing of a file literal; Studio shows a `File` value as JSON.

## Assumptions

- No new ADR is needed: ADR 0046 *Kinds* already names files as a kind with inline Base64 for small content, and
  function-based byte access. The inline-only bound is this spec's scoping, recorded here.
- Pre-stable: stored fixtures and executables affected by the new request model are regenerated, without shims. The
  request model's new members stay off the wire when empty, so no stored request changes.
- HttpEndpoint keeps `[Version("1.1.0")]`: its new inputs are optional and its new outputs additive, activity
  versioning (§E2.8) is a draft, and compatibility starts at the first stable release (spec 1245 changed Dispatch
  Workflow's outputs the same way). The activity contract baseline records the new members.
