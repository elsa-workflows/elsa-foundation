# Feature Specification: Send HTTP Request parity

**Feature Branch**: `agent/claude/3052-send-http-request-parity`

**Created**: 2026-11-29

**Status**: Implemented — PR #6329; approved by the coordinator 2026-11-29 (FR-011 confirmed; Variable authorization folded), FR-011a decided 2026-11-30

**Input**: Part of initiative #3052. The analysis in PR #6313
(`docs/initiatives/3052/2026-11-29-elsa3-send-http-request-conversion.md`) splits the Elsa 3 Send HTTP Request findings
into faithful conversions and author adjustments. Joey accepted its four decisions on 2026-11-29 ("Yes, all four").
This spec applies them. Status-code outcomes are already handled by #6306 (PR #6323) and are not repeated here.

## Problem

A real migration dry run (51 definitions) leaves the Send HTTP Request family as the largest cluster of refusals. It
sits on HTTP-heavy definitions, including reusable executors that block the workflows that call them. Per finding:
`ParsedContent` captured 26, `Content` must be a known literal 24, `RequestHeaders` must be a literal map 20, `Result`
captured 11. Two behaviour warnings fire on every node whether or not they apply.

Example: an Elsa 3 flow request that posts a computed JSON order with a computed tenant header and token, and reads a
field of the parsed response.

```json
{
  "type": "Elsa.FlowSendHttpRequest",
  "url": { "typeName": "Uri", "expression": { "type": "Literal", "value": "https://api.acme.example/orders" } },
  "method": { "typeName": "String", "expression": { "type": "Literal", "value": "POST" } },
  "contentType": { "typeName": "String", "expression": { "type": "Literal", "value": "application/json" } },
  "content": { "typeName": "Object", "expression": { "type": "JavaScript", "value": "return { sku: getSku(), qty: 2 };" } },
  "requestHeaders": { "typeName": "HttpHeaders", "expression": { "type": "JavaScript", "value": "return { 'X-Acme-Tenant': getTenant() };" } },
  "authorization": { "typeName": "String", "expression": { "type": "JavaScript", "value": "return 'Bearer ' + getToken();" } },
  "parsedContent": { "typeName": "Object", "memoryReference": { "id": "AcmeOrderResponse" } }
}
```

Today:

- `content` is refused: the converter cannot tell whether a computed value is empty (Elsa 4 omits an empty body, Elsa 3
  sent it) and Elsa 4's `Content` is text while the script returns an object.
- `requestHeaders` is refused: Elsa 4 takes one literal string per header; Elsa 3 took a string or an array per header,
  from any source.
- `authorization` is **dropped** with only a warning. The converted request goes out without credentials and gets
  `401`. This is a silent behaviour change, which the faithful-or-refuse policy (D-13) does not allow.
- `parsedContent` is refused: Elsa 4 has no parsed-content output.
- `ELS3-BEHAVIOUR-HTTP-OUTCOME-SINGLE` and `ELS3-BEHAVIOUR-AUTH-HEADER-UNVALIDATED` are raised on every node, also on
  nodes where the difference they describe cannot occur.

What Elsa 3 (3.6.3, `SendHttpRequestBase.PrepareRequest`) does:

1. If `Authorization` is not null or white space, it becomes the `Authorization` header, parsed and validated unless
   `DisableAuthorizationHeaderValidation` is true. A blank value adds nothing.
2. Each `RequestHeaders` entry is added with `Headers.Add(name, values)`. The value may be a string-array map, a string
   map or an object map (a script declared `Object`); a string value counts as one value.
3. A body is sent when `ContentType` and `Content` are both non-null, including empty text. `Content` is
   `Input<object?>`, and Elsa 3 stores every input with its own declared type (`InputJsonConverter.Write` writes
   `TypeName = Input<T>.Type`), so a Content's `typeName` is always `Object` and says nothing about the value; the
   evaluated value is used as it is (an `Object` expression evaluates to its authored text for an `object` input). The
   content type alone picks the writer, by exact (case-sensitive) media type (`SelectContentWriter`): JSON
   (`application/json`, `text/json`, and any type no other writer claims) sends a string as is and serializes any other
   value as JSON; text (`text/plain`, `text/html`, `text/richtext`) sends a string as is and anything else as
   `ToString()`; XML (`application/xml`, `text/xml`, `application/soap+xml`) sends a string as is and anything else as
   `XmlSerializer` output; form builds form fields from an object and faults on text. Elsa 3.6.3 has a binary writer
   for `application/octet-stream` but never registers it (`HttpFeature.cs` lines 187-190 register the text, JSON, XML
   and form writers only), so on a default host `application/octet-stream` goes through the JSON fallback like any
   unlisted media type.
4. `ParsedContent` is the response body parsed by the response content type: JSON is parsed into an object for an
   `Object` capture (text for a `String` capture), text stays text, XML stays text for a `String` capture and faults
   for an `Object` capture, other types become a file, an empty body is `null`.

## User Scenarios & Testing

### User Story 1 - Computed headers and credentials convert (Priority: P1)

A migration engineer converts a workflow whose requests compute headers and an authorization value in JavaScript. The
converted request sends the same headers and the same `Authorization` header as Elsa 3 did. A credential written as a
literal in the definition is not carried forward silently: the conversion is refused with guidance to move it to an
http connection.

**Why this priority**: the largest single reduction in refusals (header maps and their type mismatches), and it removes
the one silent behaviour change (dropped credentials).

**Independent Test**: convert the example above with only `requestHeaders` and `authorization` set, publish it in
Elsa 4, run it against a test endpoint and compare the received headers with Elsa 3's.

**Acceptance Scenarios**:

1. **Given** a literal header map `{"Accept": ["application/json", "text/plain"], "X-Acme-Tenant": "north"}`, **When**
   converted and run, **Then** the request carries `Accept: application/json, text/plain` and `X-Acme-Tenant: north`.
2. **Given** a JavaScript header map declared `HttpHeaders` or `Object` returning one string or an array per header,
   **When** converted, **Then** it publishes without a type-mismatch finding and sends those headers.
3. **Given** a JavaScript `authorization`, or one bound to a Variable whose type can be a string, **When** converted, **Then** the converted `RequestHeaders` adds an
   `Authorization` header with the script's value whenever it is not blank, next to the authored headers, and a warning
   advises moving the credential to an http connection.
4. **Given** a non-blank literal `authorization`, **When** converted, **Then** the conversion is refused with guidance
   to create an http connection, bind it to the converted node's Connection, and clear Authorization.
5. **Given** no `authorization` (or a blank literal), **When** converted, **Then** no authorization warning is raised.

---

### User Story 2 - Computed request bodies convert (Priority: P1)

A migration engineer converts requests whose body is computed: text from a script or template, or an object posted as
JSON. The converted request sends the same body.

**Why this priority**: the second largest refusal cluster, on the same HTTP-heavy definitions.

**Independent Test**: convert requests with String-declared, Liquid and Object-declared JSON content, publish, run and
compare the received body with Elsa 3's.

**Acceptance Scenarios**:

1. **Given** computed content that evaluates to empty text, **When** converted and run, **Then** an empty body is sent
   with the authored content type, as Elsa 3 did.
2. **Given** JavaScript content with a literal content type Elsa 3's JSON writer handled, **When** it returns an object,
   **Then** the converted request sends that object as JSON; **When** it returns a string, **Then** it sends the string
   as is; **When** it returns null or nothing, **Then** no body is sent.
3. **Given** JavaScript content with a text or XML content type, **When** it returns a string, **Then** the string is
   sent as is; **When** it returns any other value, **Then** the step faults at run time with a message naming the node,
   the content type and the value's kind, and the conversion raises a warning saying so.
4. **Given** computed content with a form content type, or with a computed content type, **When** converted, **Then**
   the conversion is refused with guidance specific to that case.
5. **Given** literal empty content with a content type, **When** converted, **Then** it converts and sends an empty body.

---

### User Story 3 - Parsed responses convert, with a plain warning (Priority: P2)

A migration engineer converts a workflow that captures `ParsedContent` into a variable and reads fields from it. The
converted workflow captures the response body into that variable, parsed as JSON. A warning states plainly that an
empty or non-JSON response now faults the capture, where Elsa 3 returned null, the text or a file, and that a JSON body
served under a non-JSON content type is now parsed, where Elsa 3 returned the text.

**Why this priority**: the largest refusal count, but the mapping is exact only for JSON responses; the decision accepts
the documented difference.

**Independent Test**: convert a capture of `ParsedContent` into an Object variable, run it against an endpoint returning
JSON (fields readable downstream) and one returning an empty body (the capture faults, as the warning says).

**Acceptance Scenarios**:

1. **Given** `ParsedContent` captured into an `Object` (or untyped) workflow variable, **When** converted, **Then** the
   Elsa 4 node captures `ResponseBody` into that variable with a JSON conversion and the warning above is raised.
2. **Given** `ParsedContent` captured into a `String` variable, **When** converted, **Then** the Elsa 4 node captures
   `ResponseBody` into that variable as text and `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-TEXT` is raised (FR-015). **Given**
   a variable of any other type, **Then** it stays refused, with guidance that names the change in the Elsa 3 workflow.
3. **Given** `ParsedContent` captured into something that is not a workflow variable, **When** converted, **Then** it
   is refused with guidance to capture it into an Object workflow variable.
4. **Given** `Result` captured, **When** converted, **Then** it stays refused with guidance to read `StatusCode`,
   `ResponseBody` or `ResponseHeaders` instead and to remove the `Result` capture before converting. *(Amended by
   #6418, see FR-017: a capture nothing uses is dropped; a use of the captured variable is refused where it is used.)*

---

### User Story 4 - Warnings only where they apply (Priority: P3)

A migration engineer reads the conversion report and sees an HTTP behaviour warning only on nodes where the behaviour
actually differs.

**Acceptance Scenarios**:

1. **Given** a `SendHttpRequest` in a Flowchart with an outgoing `Done` connection, **When** converted, **Then** `Done`,
   `Failed` and `Timeout` all lead to its target, as in Elsa 3 (#6341).
2. **Given** the Elsa 3 server's HTTP time-out is not configured, **When** a request is converted, **Then** it is refused
   with guidance that says how to supply it (#6341).
3. **Given** a node without a folded `Authorization`, **When** converted, **Then**
   `ELS3-BEHAVIOUR-AUTH-HEADER-UNVALIDATED` is not raised; **Given** a folded script `Authorization` with validation on,
   **Then** it is raised.

### Edge Cases

- `RequestHeaders` null: stays refused (Elsa 3 faults on null request headers).
- Header map from a Liquid template or a Variable expression combined with a script `Authorization`: refused with
  guidance to compute the headers in JavaScript (the fold composes JavaScript only).
- `Authorization` from Liquid or an Object expression, or from a Variable whose type cannot be a string (a number,
  boolean, collection or other typed value), or from a variable the conversion cannot name: refused with guidance to
  move the credential to a connection, or to compute it in JavaScript.
- A literal header map with its own `Authorization` entry plus a computed `authorization` input: refused (Elsa 3
  faulted whenever the input was not blank: the header takes one value). For a JavaScript header map the converter
  cannot see the entry; there the converted request sends the input's value when it is not blank.
- Authorization value with extra white space (`Bearer  abc`): Elsa 3's parse normalized it; Elsa 4 sends it as written.
  Receivers do not distinguish these.
- A content-type header in `RequestHeaders`: Elsa 3 faulted; Elsa 4 drops it. Unchanged; no working Elsa 3 workflow
  does this.
- Object content returning a `Date`: Elsa 4 sends JavaScript's ISO text; Elsa 3 sent .NET's round-trip text. Same
  instant, possibly different digits. Accepted under decision 2 ("same JSON value").
- Content from a Variable expression: carried when the variable is a String workflow variable; otherwise refused with
  guidance to read the variable in a JavaScript expression (the converter cannot tell whether the variable holds text,
  which Elsa 3 sent as is, or an object).
- `ParsedContent` captured into anything that is not a workflow variable (a container variable, a memory slot): refused
  with `ELS3-ACTIVITY-MEMBER-SEMANTICS-CHANGED` and guidance to capture it into an Object workflow variable (Elsa 4
  parses it only when captured into a workflow variable).
- Literal `Content` (empty included) without a content type: refused at `ContentType`, as before this spec. Elsa 3
  sent no body there (`contentType != null && content != null`); Elsa 4 would send the bound Content.
- A header map from a Liquid template: refused (it renders text; Elsa 3 read a JSON map from that text, Elsa 4 reads a
  map only). A JavaScript header map that returns JSON text is parsed, as Elsa 3 converted text to `HttpHeaders`; a
  blank string result is no headers, as in Elsa 3.

## Requirements

### Functional Requirements

**Part 1 — request headers and authorization**

- **FR-001** (Elsa 4): `SendHttpRequest.RequestHeaders` takes a map from header name to one string or an array of
  strings, read as `WriteHttpResponse.Headers` is (#5803). Several values of one header are sent as the platform sends
  several values of one request header (comma-separated on one line), and headers are added without validation.
- **FR-002** (converter): a literal or static `Object`-expression header map is carried: one value stays one string,
  several values an array. An empty literal binds nothing.
- **FR-002a** (converter): a literal map declared `HttpHeaders` is bound as an `Object` map of the Elsa 4 member's shape,
  so it raises no `VF-IMP-008` (that finding came from literal maps declared `HttpHeaders` against the old one-string
  member).
- **FR-003** (converter): a JavaScript header map declared `HttpHeaders`, `Object` or a compatible dictionary is carried as
  a script that parses a string result as JSON, a blank string as no headers (Elsa 3 converted text to `HttpHeaders`
  and blank text to null); it publishes without
  `VF-IMP-008`. A Liquid header map is refused with guidance to compute the headers in JavaScript.
- **FR-004** (converter): a JavaScript `Authorization`, or a Variable `Authorization` reading a workflow variable typed
  `String` or untyped (`Object`), is folded into `RequestHeaders` as one JavaScript expression that
  evaluates the authored headers and the authorization script, and sets `Authorization` (replacing any entry of that
  name, in any letter case) to the authorization value's text when it is neither null, undefined nor blank. Headers may
  be absent, a literal map, a static Object map or JavaScript; with a Liquid or Variable header map, or a literal map
  that names `Authorization` itself, the conversion is refused with guidance. A Variable source is composed as a
  `getVariable` read inside the one script (not a whole-variable input binding), which a run test proves.
- **FR-005** (converter): the fold raises `ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`, reworded: the credential is
  sent as a request header computed as in Elsa 3 and kept in workflow state; move it to an http connection.
- **FR-006** (converter): a non-blank literal `Authorization` (or one from an Object or Liquid expression, or a Variable
  outside FR-004) is
  refused with guidance: create an http connection for the endpoint, bind it to the converted node's Connection, and
  clear Authorization before converting (or, for a computed value, compute it in JavaScript). A blank or absent value
  converts with nothing to fold and no warning. The drop-with-warning path is removed.
- **FR-007** (converter): `ELS3-BEHAVIOUR-AUTH-HEADER-UNVALIDATED` is raised only when an `Authorization` is folded and
  `DisableAuthorizationHeaderValidation` is not `true`.

**Part 2 — request body**

- **FR-008** (Elsa 4): `SendHttpRequest` sends a body whenever `Content` is not null, empty text included, with the
  content type (default `text/plain`).
- **FR-009** (converter): literal `Content` is carried as it is, whatever the content type, a computed content type
  included (as before this spec: Elsa 3's JSON, text and XML writers all sent text as is). Literal empty `Content` now
  converts too (it is no longer refused for being empty). Literal content without a content type stays refused at
  `ContentType`, as before.
- **FR-010** (converter): Liquid content (always text) and a Variable reading a String workflow variable convert for a
  literal JSON, text or XML content type (every such writer sent text as is): the template is carried declared
  `String`, and the variable is read by a String script. The Elsa 3 `typeName` is not used: Elsa 3 always stored
  `Object`. With a form or computed content type they are refused, as any computed content (FR-013).
- **FR-011** (converter): JavaScript `Content` with a literal `ContentType` that Elsa 3's JSON writer handles
  (`application/json`, `text/json`, or any media type no other registered Elsa 3 writer claims, matched
  case-sensitively; `application/octet-stream` is one of them) converts
  to a String JavaScript expression that returns the script's value unchanged when it is a string, null or undefined,
  and its JSON text otherwise.
- **FR-011a** (converter, coordinator decision 2026-11-30, option A): JavaScript `Content` with a text or XML content
  type converts to a String JavaScript expression that returns a string unchanged and null or undefined as no body, and
  throws for any other value with a message naming the node, the content type and the value's kind (never the value).
  The conversion raises `ELS3-BEHAVIOUR-HTTP-CONTENT-TEXT-ONLY`. Exact for text; where Elsa 3 sent .NET text (a type
  name, `True`, a culture-formatted number), Elsa 4 fails loudly, the run-time check spec 1248 uses.
- **FR-012** (converter): an `Object`-expression `Content` with a JSON, text or XML content type converts to literal text
  holding the authored text unchanged (Elsa 3 evaluated it to that text and sent it as is); a blank one sends no body.
- **FR-013** (converter): computed content that cannot convert is refused with one of these guidance lines:
  - form (`application/x-www-form-urlencoded`): rebuild the request after conversion, computing the form body as text,
    for example `'sku=' + encodeURIComponent(sku) + '&qty=2'`, and keep the content type;
  - computed content type: set a literal content type;
  - Variable expression of a non-String or unknown variable: read the variable in a JavaScript expression.

**Part 3 — response reading and outcome warning**

- **FR-014** (converter): a `ParsedContent` capture into a workflow variable typed `Object`/untyped converts to a
  `ResponseBody` capture into that variable with a JSON conversion, and raises a new behaviour warning stating both
  differences:
  - an empty body, or one that is not valid JSON, faults the capture in Elsa 4, where Elsa 3 returned null (empty
    body), the text (text responses) or a file (other content types); an XML response faulted in Elsa 3 too;
  - a JSON body served under a non-JSON content type (`text/plain`) or without one is parsed into an object in Elsa 4,
    where Elsa 3 picked its parser by the response content type and returned the text. This one is silent: no fault.

  Elsa 4 cannot follow Elsa 3 here: a capture's conversion sees the body text, not the response content type, so the
  conversion cannot choose by it. This is the documented, accepted difference of decision 3; the warning names it so
  the author can check the endpoint's content type (analysis PR #6313, item 6a).
- **FR-015** (converter; changed 2026-12-07, it was a refusal): a `ParsedContent` capture into a `String` variable
  converts to a `ResponseBody` capture into that variable, the body as text, with no conversion. No change in the
  Elsa 3 workflow could lift the refusal, so it left the migrator without a way on. The capture raises behaviour warning
  `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-TEXT` at the capture, which names the variable and the three cases in which
  Elsa 3 stored something else:
  - an empty body: Elsa 3 stored null, Elsa 4 stores an empty text;
  - a content type that holds neither `json` nor `xml` and is not `text/plain` or `text/html` (`text/csv` included), or
    no content type: Elsa 3 stored a file object, Elsa 4 stores the body as text;
  - a content type that names a charset other than UTF-8: Elsa 3 read the bytes as UTF-8 all the same (or by their byte
    order mark); Elsa 4 reads them in the named charset, and fails the activity when the host does not know it.

  The guidance asks for no change when the endpoint answers JSON, XML or text with a body in UTF-8; otherwise it says
  what to check in the readers of the variable, with a before and after for a null check, in the Elsa 3 workflow.
  Changing the variable to Object (FR-014) stays an option for a JSON endpoint, not a need.
- **FR-016** (converter): other `ParsedContent` captures stay refused, with guidance that names the change in the
  Elsa 3 workflow: change the variable to Object, so that the capture converts under FR-014, when the endpoint always
  answers with JSON.
- **FR-017** (converter): the `Result` refusal's guidance reads: read `StatusCode`, `ResponseBody` or `ResponseHeaders`
  instead of the response object; remove the `Result` capture before converting.
  - *Amended by #6418:* a `Result` capture that nothing uses is dropped instead of refused. Elsa 3's value was the live
    response object, which was never persisted, so such a capture has no effect. Every read of the variable or memory
    slot it was captured into (a direct binding, a JavaScript or Liquid expression that names it or its generated
    accessor, a computed variable read, a script construct that can reach a variable without naming it, such as
    `globalThis` or `eval`) is refused where it is read, with guidance to capture `StatusCode`, `ParsedContent` or `ResponseHeaders` into
    variables of their own. A capture into a container variable, into an id declared more than once, or into an
    undeclared slot with the id of a loop's per-pass variable keeps the refusal above, at the capture. A variable
    declared as `HttpResponseMessage` whose capture is dropped raises no unregistered-type notice. Since #6433 the
    script conversion refuses those script constructs for every variable, with its own codes.
- **FR-018** (converter; replaced 2026-12-24, #6341): Elsa 3's non-flow `SendHttpRequest` completed with `Done` after
  every result, so its `Done` connection MUST become one from `Done`, `Failed` and `Timeout` to the same target. The
  warning `ELS3-BEHAVIOUR-HTTP-OUTCOME-SINGLE` is removed.
- **FR-018a** (converter; added 2026-12-24, #6341): both request activities MUST get the Elsa 3 server's HTTP time-out as
  their `Timeout`, from the converter setting `SourceHttpTimeout` (`--source-http-timeout` in the CLI). Without the
  setting each request is refused with `ELS3-ACTIVITY-HTTP-TIMEOUT-UNKNOWN`: the export does not hold the value.

**Cross-cutting**

- **FR-019**: new and reworded diagnostic codes are registered in the migration code table, the spec 236 diagnostic-code
  contract and the Mapping README; affected fixtures are regenerated in place (pre-stable: no compatibility shims).

### Key Entities

- **Elsa 3 Send HTTP Request node**: `Elsa.SendHttpRequest` / `Elsa.FlowSendHttpRequest` with inputs `Content`,
  `ContentType`, `RequestHeaders`, `Authorization`, `DisableAuthorizationHeaderValidation` and outputs `ParsedContent`,
  `Result`.
- **Elsa 4 Send HTTP Request**: `Elsa.Http.SendHttpRequest`, inputs `Content` (text), `ContentType`, `RequestHeaders`
  (string-or-array map after FR-001), `Connection`; one result with `StatusCode`, `ResponseBody` (formatted text),
  `ResponseHeaders`.

## Success Criteria

### Measurable Outcomes

- **SC-001**: on the dry-run selection, the `RequestHeaders` literal-map refusals and the `HttpHeaders` type-mismatch
  findings on Send HTTP Request nodes drop to zero except for Liquid maps (FR-003) and Variable maps combined with an
  authorization (FR-004).
- **SC-002**: no converted Send HTTP Request loses an Elsa 3 `Authorization` value silently: every node with one either
  folds it or is refused.
- **SC-003**: the "Content must be a known literal" refusals drop to the form, computed-type and Variable cases of
  FR-013.
- **SC-004**: `ParsedContent` refusals drop to captures into variables that are neither `Object`/untyped nor `String`.
- **SC-005**: the two narrowed warnings appear only on nodes matching FR-007 and FR-018.
- **SC-006**: an integration test shows, for each converted shape (headers with several values, folded authorization,
  empty String body, object JSON body, string returned by an Object script, parsed JSON response, empty response
  faulting), the same request or captured value as Elsa 3's documented behaviour.

## Assumptions

- **Mechanism for decision 2 (object content as JSON), confirmed by the coordinator.** The decision names the
  `JsonString` conversion. That profile serializes *every* value, so a string returned by an `Object`-declared script
  (common: the designer default type is `Object`, and authors often `return JSON.stringify(...)`) would be sent quoted.
  Elsa 3.6.3's JSON writer (`ContentWriters/JsonContentFactory.cs`) sends a string as is and serializes anything else:

  ```csharp
  var text = content as string ?? JsonSerializer.Serialize(content);
  ```

  and `SendHttpRequestBase.SelectContentWriter` falls back to that writer for any media type no other writer claims
  (`?? new JsonContentFactory()`). FR-011 therefore wraps the script so a string passes through and any other value
  becomes its JSON text: the same JSON value the decision accepted, and no double-encoded string.
- Studio edits `RequestHeaders` through the generic dictionary editor, as it does `WriteHttpResponse.Headers`; no Studio
  change is needed for FR-001. Studio leaves `Content` unset when the field is cleared, so FR-008 does not make a cleared
  field send an empty body (verified in the plan).
- FR-001 and FR-008 change an Elsa 4 activity's input contract before the first stable release; no ADR is needed (they
  follow the existing `WriteHttpResponse.Headers` shape and Elsa 3 semantics). Existing Elsa 4 workflows with a literal
  single-string header map keep working, because a single string per header still reads.
- The non-flow `Done` mapping onto `Failed`/`Timeout` (analysis item 7, faithful alternative) needs a JTest probe of Elsa
  3's empty-port completion; this spec only narrows the warning.

## Out of scope

- Status-code outcomes and status lists (#6306).
- Form content, cleared or computed status lists, a `Result` that is used (FR-017 as amended by #6418): these stay
  with the author, with the sharper guidance above. A host that registered Elsa 3's binary writer itself is not modelled.
- The `charset=utf-8` parameter Elsa 4 adds to the content type, and the extra content headers in `ResponseHeaders`.
- Retry and resilience strategies.
