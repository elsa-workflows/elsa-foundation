# Elsa 3 Send HTTP Request → Elsa 4: what converts faithfully and what stays with the author

This analysis covers `Elsa.SendHttpRequest` and `Elsa.FlowSendHttpRequest` (Elsa 3.6.3) and their Elsa 4
counterpart, the Elsa 4 `SendHttpRequest` (`Elsa.Activities.Http.Activities.SendHttpRequest`). It follows the faithful-or-refuse policy: the converter either produces an
Elsa 4 workflow that behaves as the Elsa 3 one did, or refuses with guidance the author can act on.

Sources:

- Elsa 3.6.3: `src/modules/Elsa.Http/Activities/SendHttpRequestBase.cs`, `FlowSendHttpRequest.cs`,
  `SendHttpRequest.cs`, `ContentWriters/*`, `Parsers/*`, `Models/HttpHeaders.cs`,
  `Extensions/HttpActivityExecutionContextExtensions.cs`.
- Elsa 4: `extensions/Http/src/Activities/Activities/SendHttpRequest.cs`.
- Converter: `extensions/Elsa3/src/Mapping/ActivityMap/Elsa3BuiltInActivityMap.Entries.cs` (`SendHttpRequest(...)`),
  `Conversion/Elsa3ActivityNormalizer.cs`, `Conversion/Elsa3ActivityNormalizer.MemberDefaults.cs`,
  `Services/Elsa3ValueFlowLowerer.cs`.

## Problem

A migration dry run over a real Elsa 3 export showed the Send HTTP Request family as the largest cluster of
conversion findings: 23 definitions, six kinds of refusal (items 1 to 6 below) plus three behaviour warnings. Example: an Elsa 3 flow request that posts a computed JSON
order and reads a field of the parsed response.

```json
{
  "type": "Elsa.FlowSendHttpRequest",
  "url": { "typeName": "Uri", "expression": { "type": "Literal", "value": "https://api.acme.example/orders" } },
  "method": { "typeName": "String", "expression": { "type": "Literal", "value": "POST" } },
  "contentType": { "typeName": "String", "expression": { "type": "Literal", "value": "application/json" } },
  "content": { "typeName": "Object", "expression": { "type": "JavaScript", "value": "return { sku: getSku(), qty: 2 };" } },
  "requestHeaders": { "typeName": "HttpHeaders", "expression": { "type": "JavaScript", "value": "return { 'X-Acme-Tenant': getTenant() };" } },
  "authorization": { "typeName": "String", "expression": { "type": "JavaScript", "value": "return 'Bearer ' + getToken();" } },
  "expectedStatusCodes": { "typeName": "Int32[]", "expression": { "type": "Object", "value": "[\"201\",\"409\"]" } },
  "parsedContent": { "typeName": "Object", "memoryReference": { "id": "AcmeOrderResponse" } }
}
```

Today every one of the computed `content`, `requestHeaders`, `authorization` and `parsedContent` lines produces a
refusal or a warning. The `201`/`409` connections were refused too, until the status-code fix (item 1) landed.

## Summary

| # | Difference | Finding | Faithful mapping? | Needs | Size |
|---|---|---|---|---|---|
| 1 | Status-code connections | `ELS3-ACTIVITY-GRAPH-OUTCOME-UNMAPPED` | Yes (fixed) | converter | done |
| 2a | Computed **String** content may be empty | `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT` | Yes, after an Elsa 4 runtime change | runtime + converter | S |
| 2b | Computed **object** content with a JSON content type | same | Yes, with a JSON-string conversion; byte-level escaping may differ (decided: faithful). Needs Elsa 4 to honour the conversion on script and whole-variable inputs and to pass a string value through unchanged | runtime + converter | M |
| 2c | Object content with text, form or XML content types | same | No for objects and dictionaries, form and XML; JSON element or scalar content under text types, and unlisted media types, left to the spec | author | — |
| 3 | Header map not literal, or a header with several values | `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT` | Yes, after an Elsa 4 runtime change (mirror of the response-headers fix) | runtime + converter | M |
| 4 | `HttpHeaders`-declared literal map into Elsa 4 `RequestHeaders` | `VF-IMP-008` | Same fix as 3 | (with 3) | — |
| 5 | Expected status list cleared or computed | `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT` (literal null: `ELS3-ACTIVITY-NULL-UNCONVERTIBLE`) | Static `Object` lists: yes (fixed). Cleared or computed lists: no | author | — |
| 6a | `ParsedContent` captured | `ELS3-ACTIVITY-MEMBER-SEMANTICS-CHANGED` | Not provable; a JSON-conversion mapping is exact for nonempty JSON responses (decided for Object captures: convert, with a warning) | converter | M |
| 6b | `Result` captured | `ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE` | No; the author reads the other outputs | converter (guidance) | S |
| 7 | Non-2xx without expected codes | `ELS3-BEHAVIOUR-HTTP-OUTCOME-SINGLE` (warning) | Warning is mostly noise; narrow it | converter | S |
| 8 | `Authorization` input | `ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION` (warning) | Yes, by folding it into `RequestHeaders`; today it is dropped with only a warning (decided: fold a script, refuse a literal token) | converter (the fold depends on item 3's converter narrowing; on its runtime change whenever `RequestHeaders` is a script, and for literal headers with several values or declared `HttpHeaders`) | M |
| 9 | `DisableAuthorizationHeaderValidation` | `ELS3-BEHAVIOUR-AUTH-HEADER-UNVALIDATED` (warning) | Narrow: raise only when a script `Authorization` is folded in and validation was on | converter | S |

Sizes: S is up to a day including tests, M is two to four days, L is more than a week.

## The two activities side by side

| Aspect | Elsa 3.6.3 | Elsa 4 |
|---|---|---|
| `Content` | `Input<object?>`; written by the content factory the content type selects | `string?`; sent as `StringContent` |
| Body sent when | `ContentType != null && Content != null` | `Content` is not null **and not empty** |
| Content-type header | Exactly as authored for JSON, text and XML (`RawStringContent`, no charset); a content type with parameters (`application/json; charset=utf-8`) faults, because `new MediaTypeHeaderValue(...)` takes no parameters; form uses its own `HttpContent` (the binary writer exists but a default host does not register it) | `StringContent` appends `; charset=utf-8` to a media type without parameters; with parameters it appears to fault too (its `MediaTypeHeaderValue(mediaType, charset)` takes a bare media type; not checked by running it) |
| `ContentType` default | none (no body without it) | `text/plain` |
| `RequestHeaders` | `HttpHeaders` = `Dictionary<string,string[]>`; JSON reads a string or an array per header; added with validation (`Headers.Add`) | `IDictionary<string,string>`; one value per header; added without validation |
| `Authorization` | `string?`; parsed with `AuthenticationHeaderValue.Parse` unless validation is disabled | removed; credentials come from a bound `Connection` |
| Outputs | `StatusCode`, `ParsedContent` (object), `ResponseHeaders` (response headers only), `Result` (`HttpResponseMessage`, not serializable) | one result record: `StatusCode`, `ResponseBody` (string, formatted content), `ResponseHeaders` (response **and** content headers) |
| Flow outcomes, codes listed | the matching code or `Unmatched status code`, **plus `Done`** for every response; `Failed to connect`; `Timeout` | the matching code or `Unmatched status code` only; `Failed`; `Timeout` |
| Flow outcomes, list cleared | `Done` for every response | `Done` for 2xx, `Failed` for other statuses and for transport failures |
| Retry | resilience strategy / obsolete `EnableResiliency` | none on the activity (one credential-refresh retry on 401 through the connection) |

## 1. Status-code connections (context only)

Elsa 3 fires the code outcome and `Done` together, so a node can have a `201` connection and a `Done` connection and
both run. Elsa 4 fires one outcome; the converter already maps the Elsa 3 `Done` port onto every value outcome
(`Outcome("Done", ValueOutcomesPlaceholder)`), so both targets still run. In the dry run the code connections were
refused because lists in `Object` syntax (`"[\"201\"]"`) and quoted items were not read as a fixed list. The
status-code fix now reads them and normalizes them to a `List<Int32>` literal. Nothing is left for this analysis.

## 2. `Content` must be literal String content whose body presence is known

**Finding:** `Input 'Content' must be literal String content whose body presence is known; a computed or referenced
String may be empty, in which case Elsa 4 omits the body and its headers.` The converter refuses **every**
non-literal `Content` (JavaScript, Liquid, Variable, Object syntax), because it cannot tell whether the value is empty,
and does not look at its type. 22 findings.

The refusal hides three different cases, plus one left to the spec: static `Content` in `Object` syntax. Publication
resolves an `Object` input's conversion with the member's own type as source (`RuntimeInputBindingCompiler.CompileObjectInput`),
and `elsa.json-string@1` accepts only typed or structured sources, so 2b's binding does not apply to it as described;
it stays refused until the spec decides it.

### 2a. A computed String

Elsa 3:

```csharp
if (contentType != null && content != null)
{
    var factories = context.GetServices<IHttpContentFactory>();
    var factory = SelectContentWriter(contentType, factories);
    request.Content = factory.CreateHttpContent(content, contentType);
}
```

An empty string is not null, so Elsa 3 sends `Content-Type: application/json` and `Content-Length: 0`.

Elsa 4:

```csharp
if (string.IsNullOrEmpty(Content)) return;
```

An empty string sends no body and no content type.

Example: `content` is the Liquid template `{{ Variables.AcmeNote }}` with content type `text/plain`. When
`AcmeNote` is empty, Elsa 3 posts an empty `text/plain` body; Elsa 4 posts nothing. A receiver that requires the
content type (for example one that answers `415 Unsupported Media Type` without it) behaves differently.

**Faithful mapping:** none in the converter alone; the value is only known at run time. One small Elsa 4 runtime
change makes body presence exact (the charset parameter under "Other differences" still applies): send a body when `Content` is not null, even when it is empty (`if (Content is null) return;`).
After that, the converter carries computed `Content` declared String unchanged (provided Elsa 4 turns the script
result into a string as Elsa 3 did for a String declaration; Elsa 4 converts only a value of the matching kind, so a
String-declared script that returns a number or object needs confirming) for content types whose Elsa 3 factory
passes a string through: JSON (including the fallback for unlisted media types), text and XML, and only when
`ContentType` is a literal of one of those types. A computed `ContentType` stays refused mainly because of values that worked in Elsa 3:
if it evaluates to null, Elsa 3 sends no body (`contentType != null && content != null`) while Elsa 4 defaults to
`text/plain` and sends it; if it is blank, Elsa 3 picks the JSON writer and sends `application/json` while Elsa 4 sends
`text/plain; charset=utf-8`. (It could also be form, where Elsa 3 faulted.) So computed String content
under a computed `ContentType` stays refused; literal String content there is carried today, and the spec should
refuse it too. For
`application/x-www-form-urlencoded` Elsa 3 faults on a string (`FormUrlEncodedHttpContentFactory` deserializes the
serialized string into a dictionary), while Elsa 4 sends it; that stays refused. `application/octet-stream` is not
such a case on a default host: Elsa 3.6.3 registers only the text, JSON, XML and form writers (`HttpFeature`), so
`BinaryContentFactory` is never selected and octet-stream takes the JSON fallback like any unlisted type (a host that
registers the binary writer itself faults on a string instead). The same gap applies today to literal
String content under the form type, which the converter carries; the spec should refuse it there too. This differs from item 9, where only some values
faulted in Elsa 3 and Elsa 4 is accepted with a warning: here every
String body under the form type, spelled exactly as Elsa 3's factory lists it, faulted (Elsa 3 matched media
types by exact, case-sensitive comparison, so another casing appears to behave as an unlisted type and take the JSON
fallback; the same holds for the text and XML rows in 2c; not checked by running it), so the node never worked in Elsa 3, and refusing it blocks no working
workflow while keeping Elsa 4 from sending a request Elsa 3 never sent. The converter
also drops its refusal of a literal
empty `Content` with a content type ("is empty String content: Elsa 3 attaches an empty body and content type, while
Elsa 4 omits the body and its headers"), which the runtime change makes wrong. One case turns the other way: a
literal empty `Content` with no content type is carried today, and Elsa 3 sent no body for it (no content type, no
body). After the runtime change Elsa 4 would send an empty `text/plain` body, so the converter must leave `Content`
unbound (or refuse it) when it is a literal empty string and `ContentType` is absent or null.

**Decided (see Decisions):** an empty but non-null `Content` sends an empty body. The open point for the spec is a
Studio requirement: clearing the field must leave `Content` unset (null), not `""`, so that a `GET` does not start
sending an empty `text/plain` body.

**Size:** S (runtime change, test, converter narrowing to "String-typed or declared String", removal of the
literal-empty refusal).

### 2b. A computed object with a JSON content type

Elsa 3's `JsonContentFactory` serializes a non-string object with `JsonSerializer.Serialize(content)` (default
options). The JavaScript `return { sku: getSku(), qty: 2 };` is an `ExpandoObject` and goes out as
`{"sku":"ACME-1","qty":2}`.

Elsa 4's `Content` is a string. The script result is a structured value, not text.

**Faithful mapping:** bind `Content` with the `JsonString` conversion (profile `elsa.json-string@1`, which serializes a
structured value into a plain String target) when `ContentType` is a literal JSON media type without parameters (`application/json`, `text/json`, or `+json`;
Elsa 3 matched by exact media type, otherwise fell back to the JSON factory too; with parameters Elsa 3 faults, and
Elsa 4's `StringContent` appears to fault as well, so carrying them needs no refusal; the spec confirms this with a
test). It is faithful only when the runtime value is not a string: Elsa 3's
`JsonContentFactory` sends a string as is (`content as string ?? JsonSerializer.Serialize(content)`), and Elsa 3
scripts on `Content` can be declared `Object` while returning `JSON.stringify(...)` (`Content` is `Input<object?>`); Elsa 4's
`SerializeJsonAsString` serializes a JSON string value again (`{"a":1}` goes out as `"{\"a\":1}"`). So either the
JSON-string step passes a string value through unchanged, as Elsa 3 did (an Elsa 4 precondition), or the converter
limits the mapping to sources proven to produce a non-string. For a non-string value the JSON value is the same. Two
byte-level differences remain:

- Elsa 3's default encoder escapes non-ASCII and HTML-sensitive characters (`é` → `\u00E9`, `<` → `\u003C`); Elsa 4
  sends the stored JSON's raw text (`RuntimeValueConversionExecutor.SerializeJsonAsString`); payloads written through
  `JsonBaseline` (`UnsafeRelaxedJsonEscaping`) keep these characters unescaped.
- Date values: Elsa 3 writes a `DateTime` in round-trip form; Elsa 4 writes what the script value holds.

**Elsa 4 preconditions:** of the whole-value sources a converted `Content` can come from, publication keeps an authored
conversion only for an activity result (`RuntimeInputBindingCompiler.CompileActivityResultInput`; a secret read keeps
one too, but `Content` is not bound to a secret). A whole-variable or workflow-request input refuses
any conversion other than plain Auto (`VariableSourceContractUnknown`, `WorkflowRequestSourceContractUnknown`). A
JavaScript or Liquid input goes through `CompileExpressionInput`, which takes no conversion; and the lowerer keeps the
declared Elsa 3 type (`Object`) for a single-valued String member, which publication refuses. So the mapping works
today for activity-result sources only. Elsa 4 must first let a whole-variable input and an expression input carry an
authored `JsonString` conversion (or an equivalent runtime step that serializes the structured result), besides the
string pass-through above.

**Decided (see Decisions):** "the same JSON value, possibly different escaping" counts as faithful. It does by the
JSON standard, and a receiver that compares bytes is rare. This is a converter change plus the runtime precondition
above, with a behaviour warning only when the script may produce dates.

**Size:** M (expression and whole-variable inputs that honour a conversion, string pass-through, a lowerer result
type that publication accepts when `JsonString` is bound, detect declared/expected object result, emit the
conversion, publish-time check, integration test that posts and compares the received body).

### 2c. Object content with any other content type

| Content type | Elsa 3 sends | Elsa 4 counterpart |
|---|---|---|
| `text/plain`, `text/richtext`, `text/html` | `content.ToString()`: for a script object (`ExpandoObject`) the text `System.Dynamic.ExpandoObject`; another dictionary gives its CLR type name; a `JsonElement`/`JsonNode` gives its `ToString()` text (raw JSON for an element object or array, indented JSON for a `JsonObject`/`JsonArray` node, the unquoted string for a string value); a scalar (number, boolean, date) gives its `ToString()` text, which for a double or date depends on the server culture | `ExpandoObject` or other dictionary: none needed, a type name is not a usable body; JSON element or scalar: stays refused until the spec decides it |
| `application/x-www-form-urlencoded` | `FormUrlEncodedContent` built from the object's fields | none; Elsa 4 sends the string as is |
| `application/xml`, `text/xml`, `application/soap+xml` | `XmlSerializer` of the object (faults for an `ExpandoObject`) | none |
| any media type no registered factory lists (for example `text/csv`, `application/vnd.acme`, and `application/octet-stream` on a default host) | JSON, through the `JsonContentFactory` fallback, as in 2b | 2b's mapping is equally faithful; the spec decides whether to include these types |

**No faithful mapping** for the `ExpandoObject` or dictionary cases of the first row and for the form and XML
rows. JSON element and scalar content under text types is undecided (left to the spec). Guidance per case:

- Form: an Elsa 4 step after conversion, because Elsa 3 faults on a string form body: "In the converted workflow, build
  the form body as text in a script, for example `'sku=' + encodeURIComponent(sku) + '&qty=2'`, and keep the content
  type; remove the object content before converting."
- Text/XML with an object: "Return the text the receiver expects from the script and declare it String."

The converter can tell these apart only when `ContentType` is literal; with a computed content type, 2b also stays a
refusal.

### Guidance text for what stays refused

Today's guidance, "Set Content to compatible nonempty literal text in the Elsa 3 workflow, or rebuild and review the
HTTP request in Elsa 4", fits none of these cases well: computed content is rarely replaceable by a literal. Split it:
String-typed computed content (after 2a: converts), object content with a JSON type (after 2b: converts), form,
and computed content type each get their own line as above.

## 3. Headers must be a literal map

**Finding:** `Input 'RequestHeaders' must be a literal header map with one value per header.` 20 findings.

Elsa 3 `RequestHeaders` is `HttpHeaders` (`Dictionary<string,string[]>`). Its JSON converter reads
`{"X-Acme-Tenant": "north"}` as `["north"]`. At send time, `GetHeaders` accepts a `string[]`, `string` or `object`
dictionary (so a script declared `Object` works too) and calls `request.Headers.Add(name, values)`. .NET writes
several values of one request header on one line, comma-separated: `{"Accept": ["application/json", "text/plain"]}`
goes out as `Accept: application/json, text/plain`.

Elsa 4 `RequestHeaders` is `IDictionary<string,string>`, one string per header, added with
`TryAddWithoutValidation`.

The normalizer accepts a literal map whose values are all scalars or one-element arrays. It keeps the Elsa 3
declaration (`HttpHeaders`, a map of string arrays), though, and the value-flow lowerer's type check runs on literals
too, so such a map appears to be refused with `VF-IMP-008` (item 4) while it is declared `HttpHeaders`. This was read
from the code, not checked by running the converter; the response-headers path avoids it by re-declaring the value as
`Object`. The normalizer refuses:

- any script, Liquid or Variable source, even one that returns one string per header;
- a static map in `Object` syntax (only the `Literal` expression type is read; the response-headers path, by
  contrast, reads an `Object` expression as a static map);
- a literal header with several values.

**Faithful mapping:** the same shape as the response-headers fix that already landed for `WriteHttpResponse.Headers`
(a member-level converter that reads a single string or an array per header). Change Elsa 4
`SendHttpRequest.RequestHeaders` to `IDictionary<string,string[]>` with that converter, and add each header with
`TryAddWithoutValidation(name, values)`. .NET then sends several values the way Elsa 3 did. The converter then:

- carries a literal or `Object`-syntax static map unchanged (arrays included), as the response-headers path does;
- carries a script declared `HttpHeaders` or `Object` and lets Elsa 4 convert the result at run time, as it already
  does for response headers. Elsa 3 also turned non-string values of an `Object`-declared script map into text
  (`{ 'X-Acme-Count': 5 }` went out as `X-Acme-Count: 5`), which the existing single-or-array converter appears not
  to do (not checked by running it); the run-time conversion must do the same, or the spec records it as a known
  difference;
- keeps refusing Liquid and Variable sources until the spec decides them (a Variable input is published through a
  different path than a script).

An alternative without a runtime change, joining several values with `", "` in the converter, matches the wire for
most headers but not for `User-Agent` (space-separated) or `Cookie`, and does nothing for scripts. Not recommended.

**Size:** M (runtime member type and converter, Studio editor for the map, converter narrowing, tests on both sides).

## 4. `HttpHeaders` value where the Elsa 4 member needs a String map (`VF-IMP-008`)

**Finding:** `Property 'RequestHeaders' declares type 'HttpHeaders', but the target member requires '…'.` (Its
"script declared as" variant applies only to an untyped single-value member, and `RequestHeaders` is a dictionary.)
16 findings in the dry run.

The converter normalizes first and lowers afterwards (`Elsa3DefinitionConverter`), and the normalizer drops a
`RequestHeaders` it refuses (item 3: scripts, Liquid, Variable, captures, `Object` syntax, multi-value literals). So
the lowerer only sees maps the normalizer kept: literal single-value maps, which still carry the `HttpHeaders`
declaration, and possibly the empty default `{}`. On `RequestHeaders` this finding comes from those, not from scripts
or variables. Whether all 16 are on `RequestHeaders` was not checked against the dry run.

The declared Elsa 3 type (`string[]` values) does not match the Elsa 4 member (`string` values). With item 3's runtime change the member becomes a string-array map, the declaration
fits (the lowerer's type check reads `HttpHeaders` as a dictionary of string arrays, which then matches the member),
and the finding goes away.

Without that change the guidance for this finding is: "Declare the literal header map's type as `Object`" (the
lowerer's type check accepts an untyped declaration). Script header maps are item 3's refusal, not this finding.
Item 3 is the better fix for both.

**Size:** included in item 3.

## 5. The expected status list

Elsa 3 `FlowSendHttpRequest.ExpectedStatusCodes` defaults to `[200]` through its default-value provider. The converter
already emits `[200]` when the member is absent or null.

| Elsa 3 list | Elsa 3 outcomes | Elsa 4 with the same list | Converter today |
|---|---|---|---|
| `[201, 409]` literal | `201`/`409`/`Unmatched status code` + `Done` | `201`/`409`/`Unmatched status code` | carries |
| `"[\"201\"]"` in `Object` syntax | same | same | carries, normalized to `[201]` |
| cleared (`[]`, blank, literal null) | `Done` for **every** response | `Done` for 2xx, `Failed` for others | refuses |
| computed by a script | whatever the script returns, at run time | outcome ports are fixed at publish time | refuses |

**Faithful mapping:**

- `Object` syntax with static JSON (items as numbers or numeric strings): treat as literal and normalize to
  `[201, 409]`. Elsa 3 read that JSON into the member's `ICollection<int>` without evaluating anything. Done by the status-code fix.
- Cleared list: no exact counterpart. Elsa 4 cannot express "every response, one branch" without codes: `Failed` also
  carries transport failures, which Elsa 3 sent to `Failed to connect`. Listing all codes is not practical.
- Computed list: no counterpart; Elsa 4 fixes the outcome ports when it publishes.

**Author guidance** (in place since the status-code fix): "Set a nonempty ExpectedStatusCodes list in Elsa 3 and review
its Done/status connections before converting. If every response should continue on one path, list the codes the
endpoint returns and connect them all to that path."

**Size:** nothing left.

## 6. `ParsedContent` and `Result`

**Finding:** `Output 'ParsedContent' is captured, but its Elsa 4 counterpart means something else.` and `Output
'Result' is captured, but Elsa 4 activity … has no such output.` 34 findings across the 23 definitions.

### 6a. `ParsedContent`

Elsa 3 reads the response body and picks a parser by the **response** content type and the **capture target's**
type:

| Response content type | Capture typed `Object` (the designer default) | Capture typed `String` |
|---|---|---|
| contains `json` | parsed JSON (`ExpandoObject`/lists) | the JSON text |
| contains `xml` | the activity faults (`XmlSerializer` for `object` over the already-read stream) | the XML text |
| `text/plain`, `text/html` | the text | the text |
| anything else | an `HttpFile` (stream, filename, content type) | an `HttpFile` |
| empty body | `null` | `null` |

Elsa 3 returns `null` when `ContentLength` is not positive (`HasContent`). It sends with the default
`HttpCompletionOption.ResponseContentRead`, so the body is buffered, and .NET computes `ContentLength` from the buffer
when the response carries no Content-Length header (chunked or decompressed responses). So `null` should mean an empty
body in practice; this was not checked by running it, and the spec's tests should include a chunked JSON response.

Elsa 4 has no `ParsedContent`. It returns `ResponseBody`, the body as text, marked as formatted content. A downstream
binding (an input, or a capture into a variable) can ask for a conversion: `{ "mode": "Json" }` parses formatted
content with the `elsa.json@1` profile into `Any`, `JsonObject` or a registered type. Leaf-activity result
captures support this (`RuntimeOutputCaptureCompiler.CompileResultProjectionOutputs`).

Example: Elsa 3 captures `ParsedContent` into the Object variable `AcmeOrderResponse`, and a later script reads
`getAcmeOrderResponse().orderId`. An Elsa 4 workflow that captures `ResponseBody` into an `Any` variable with
conversion `Json` gives the same object for a JSON response.

**Faithful mapping:** not provable, because the converter cannot see the response content type. The candidate mapping for an
Object capture, `ResponseBody` with a `Json` conversion, is exact when the response is JSON and nonempty. A String
capture would map to `ResponseBody` as is, exact only for nonempty JSON, XML, `text/plain` and `text/html` responses:
for other content types (for example `text/csv`) Elsa 3's `FileHttpContentParser` ignores the target type and yields an
`HttpFile`, and an empty body gave `null`. Decision 3 covers the Object capture only, so String captures stay refused
until the spec decides them. The Object mapping differs when:

- the response is not JSON (Elsa 3 gave the text or an `HttpFile`, or faulted for XML; Elsa 4's conversion faults when
  the body is not valid JSON);
- the body is JSON but served under a non-JSON content type, or with none (Elsa 3 picked its parser by content type
  and gave the text or an `HttpFile`; Elsa 4's conversion parses the body whatever the content type, so it captures
  the parsed value without a fault);
- the body is empty (Elsa 3 gave `null`; Elsa 4 gives `""`, and the `Json` conversion of `""` faults);
- no response arrives (transport failure or timeout): Elsa 3 wrote nothing, so the capture kept its earlier value;
  Elsa 4 completes with a null `ResponseBody`, and what the capture then does was not traced or checked by running it.

**Decided (see Decisions): convert.** The options were to keep the refusal (strict reading), or convert with the `Json` conversion plus a behaviour warning
("the response must be JSON; an empty response or a body that is not valid JSON faults the capture in Elsa 4 where
Elsa 3 gave null, the text or a file, and a JSON body under a non-JSON content type is now parsed"). Argument for converting: an Object capture whose readers use fields only worked in Elsa 3 for JSON
responses, so the fault replaces a downstream failure. Argument against: the converter cannot see the readers, and an
Elsa 3 workflow that tolerated `null` for `204 No Content` now faults.

A middle option: convert only when the node's expected status list excludes `204` and the capture is Object-typed,
and warn. More rules, same uncertainty; not recommended.

**Size:** M (capture rewrite with conversion, warning, integration test with a JSON and an empty response).

### 6b. `Result`

Elsa 3 `Result` is the live `HttpResponseMessage`, marked not serializable; it only works within one burst of
execution. Elsa 4 has no transient resources across durable bindings (`TransientResourceBinding` is rejected at
publish).

**No faithful mapping.** Guidance (refine today's): "Read `StatusCode`, `ResponseBody` or `ResponseHeaders` instead
of the response object; remove the `Result` capture before converting."

**Size:** S (guidance text only).

### Related: `ResponseHeaders` also carries the content headers

Not a finding today: the converter carries `ResponseHeaders`. Elsa 3 fills it from `response.Headers` only, so
the content headers (for example `Content-Type` and `Content-Length`) are missing; Elsa 4 adds the content headers. A reader that looks for
`Content-Type` now finds one. Additive, no change proposed.

## 7. `ELS3-BEHAVIOUR-HTTP-OUTCOME-SINGLE`

**Warning:** "Without expected status codes, a non-2xx response goes to Failed in Elsa 4; Elsa 3 completed it with
Done." It is an entry-level warning, so it is raised on **every** Send HTTP Request node.

- Flow variant: never true. The converter always gives the node a nonempty list (absent → `[200]`; cleared → refused),
  so Elsa 4 never takes the no-codes path.
- Non-flow variant inside a Sequence: no effect. An Elsa 4 Sequence continues whatever the child's outcome
  (only `Break` stops it).
- Non-flow variant connected in a Flowchart: true. Elsa 3 completes it with `Done` after its port activity, whatever
  the status. Elsa 4 picks `Done` for 2xx and `Failed`/`Timeout` otherwise.

**Faithful mapping** for the last case: connect the Elsa 3 `Done` target to Elsa 4 `Done`, `Failed` and `Timeout`.
Elsa 3 also completes with `Done` after a transport failure or timeout when the `FailedToConnect`/`Timeout` port is
empty: when the activity runs in the foreground, its scheduler invokes the completion callback at once when there
is no activity to schedule (`ActivityExecutionContextSchedulerStrategy`; the background-execution branch records a
scheduled item with no node instead, which this analysis did not trace), and the callback completes the activity with no outcome, which is
`Done`. A JTest probe would confirm it, including the background case.

**Recommendation:** raise the warning only for a non-flow node with an outgoing `Done` connection in a Flowchart, or
replace it with the mapping above.

**Size:** S.

## 8. `ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`

**Warning:** "Create an http connection and bind it to Connection. SendHttpRequest.Authorization was removed."

Elsa 3: `authorization` (for example the script `return 'Bearer ' + getToken();`) becomes the `Authorization`
request header. Elsa 4 has no such input; credentials belong to a bound http connection.

**Today the converter drops the value and only warns.** The converted workflow sends the request without credentials
and gets `401`. That is a silent behaviour change in the sense of the faithful-or-refuse policy: a warning, not a
refusal, for a difference that breaks the request.

**Faithful mapping:** Elsa 4 `RequestHeaders` adds any header without validation, so an `Authorization` entry there
behaves as Elsa 3's header did. The connection still wins when bound. Fold `Authorization` into `RequestHeaders`:

- literal authorization: refused (option B in the decision below), so it is not folded;
- a header map that also names `Authorization` (visible when the map is literal): refused. Elsa 3 set the
  `Authorization` header first and then called `Headers.Add` for each map entry, which appears to fault on a second
  value for this single-value header; the fold would instead let one value overwrite the other and send the request;
- script authorization, with literal or script headers: one script that adds the header only when the value is not
  blank, as Elsa 3 did (`if (!string.IsNullOrWhiteSpace(authorization))`):
  Elsa 4 wraps an expression-shaped input in `( … )` and runs any other text as a statement body
  (`PreparedJavaScript`); the converter's Expression mode requires one expression
  (`Elsa3ExpressionRewriter.CheckStrictMode`), so the fold must itself be one expression. Each Elsa 3 body is first lowered in Expression mode, as the lowerer lowers
  input expressions (accessors rewritten, a body with a top-level `return` already wrapped as an immediately invoked
  function), so each lowered part is already an expression. They are then combined in one immediately invoked
  function, for example
  `(function () { const a = (<lowered authorization expression>); const h = (<lowered headers expression or literal map>);
  return Object.assign({}, h, a != null && String(a).trim() ? { Authorization: String(a) } : {}); })()`.
  Putting a raw or lowered body inside `function () { … }` instead would lose a bare-expression body such as
  `'Bearer ' + getToken()`: it has no `return`, so the function yields `undefined` and the header is dropped.
  This needs both sources to be JavaScript or literal. A Liquid or Variable `Authorization`, or a script
  `Authorization` whose `RequestHeaders` is Liquid or Variable, is refused with option B's guidance until a rule
  exists for it. It depends on item 3's
  converter narrowing (accepting a script header map); it needs item 3's runtime change whenever `RequestHeaders` is a
  script (Elsa 3 accepted arrays and non-string values from a script at run time, which the converter cannot see; see item
  3 for the non-string precondition),
  and for literal headers when they have several values or are declared `HttpHeaders`.

Byte-level: `AuthenticationHeaderValue.Parse(...).ToString()` normalizes whitespace (`Bearer  abc` → `Bearer abc`);
Elsa 4 sends the value as written. Receivers rarely distinguish these.

**Decided (see Decisions): fold a script value (A), refuse a literal token (B).** The fold keeps the credential in
workflow state. Unlike Elsa 3's `Authorization` input, which was marked `CanContainSecrets`, the Elsa 4
`RequestHeaders` input is not marked sensitive. Elsa 4 removed the input on purpose so credentials live on
connections. Options:

- **A. Fold and warn** ("Move this credential to an http connection"): behaviour preserved; the credential stays in
  workflow state, now in an input not marked sensitive.
- **B. Refuse with guidance**: "Create an http connection for this endpoint, bind it to the converted node's
  Connection, and clear Authorization before converting." Faithful-or-refuse satisfied; more manual work per node.
- Not acceptable either way: today's drop-and-warn, for any source (literal, script, Liquid or Variable).

Recommendation: A for script values (the credential already came from somewhere else at run time), B for a literal
token (a credential written into the definition should not be carried forward silently).

**Size:** M for A (depends on item 3's converter narrowing, and on its runtime change for script headers and for
multi-value or `HttpHeaders`-declared literal headers), S for B.

## 9. `ELS3-BEHAVIOUR-AUTH-HEADER-UNVALIDATED`

**Warning:** "Elsa 4 does not validate the Authorization header, as if validation were disabled." Raised whenever
`DisableAuthorizationHeaderValidation` is not `true`, which is every node that left the default, **including nodes with
no `Authorization` at all**.

Elsa 3 validates with `AuthenticationHeaderValue.Parse`; an invalid value throws `FormatException`, which is not
caught, so the activity faults. Elsa 4 sends whatever is given. The main behaviour difference is "Elsa 3 faulted,
Elsa 4 sends": no working Elsa 3 workflow depends on it. Besides it, valid values differ only by item 8's whitespace
normalization.

While item 8 drops the header, nothing is validated or sent, so the warning describes nothing. After an item 8 fold,
the difference is real but only on values that faulted in Elsa 3.

**Recommendation:** raise it only when an `Authorization` value is carried into Elsa 4 (item 8 option A) and
validation was on; otherwise remove it.

**Size:** S.

## Other differences seen, not findings today

- **Charset parameter:** Elsa 3 sends `Content-Type: application/json`; Elsa 4's `StringContent` sends
  `application/json; charset=utf-8`. The converter mentions this only for a blank content type. It applies to every
  request with a body. Almost no receiver cares; a strict signature check over headers would. Fix in Elsa 4 runtime if
  wanted (set `ContentType` without charset, as Elsa 3 did): S.
- **Content headers in `RequestHeaders`:** Elsa 3 faults (`Headers.Add("Content-Type", …)` is a misused header);
  Elsa 4 drops it silently and sends the request. Every such value faulted in Elsa 3, so, as in 2a, the spec should
  refuse it: no working Elsa 3 workflow does this, and Elsa 4 would otherwise send a request Elsa 3 never sent.
- **Retry:** Elsa 3 retries through its resilience strategy when configured; Elsa 4 has none on the activity.
  `EnableResiliency: true` is already refused. A node with a resilience strategy set on the Elsa 3 activity is out of
  scope here.

## Recommendation for a spec

One spec, **"Send HTTP Request parity"**, with three parts, in this order:

1. **Request headers and authorization** (items 3, 4, 8, 9). Elsa 4 runtime: `RequestHeaders` as a string-array map
   with the single-or-array converter. Converter: carry literal and `HttpHeaders`/`Object` script maps; fold a script
   `Authorization` into the headers and refuse a literal token, and refuse Liquid or Variable sources with the same
   guidance; refuse a content header (such as `Content-Type`) in `RequestHeaders`; refuse a literal header map that also names
   `Authorization` when a script `Authorization` is folded; narrow the authorization warnings. Largest single reduction in findings
   (most of the 20 + 16, since Liquid and Variable header sources stay refused, and the two authorization warnings except on nodes with a folded script value, where the warning is kept,
   or a literal token, which becomes a refusal).
2. **Request body** (item 2). Elsa 4 runtime: empty-but-not-null content sends an empty body; expression and whole-variable inputs honour an
   authored `JsonString` conversion, which passes a string value through unchanged. Converter: carry
   String-typed computed content under a literal JSON (including unlisted media types, which Elsa 3 sent through its
   JSON writer), text or XML content type, refuse String content for the form type and under a computed content type, drop the literal-empty refusal, and leave a literal empty `Content` unbound when no content type is set; bind object content with `JsonString` for literal JSON content types, declaring a result type publication accepts
   for that binding (today the lowerer keeps the Elsa 3 `Object` declaration, which publication refuses); split the
   refusal guidance for form and computed content types.
3. **Response reading** (item 6, and item 7's narrowing). Capture `ResponseBody` with a `Json` conversion for an
   Object-typed `ParsedContent` capture, with the behaviour warning; sharper `Result` guidance.

Item 5 needs no spec: the status-code fix handled the static lists, and cleared or computed lists stay with the
author. Item 7 can ride with part 3 or be a small converter fix on its own.

## Decisions

Decided 2026-11-29 by Joey, in his words: "Yes, all four". Each question below was put with the recommendation
shown, so the recommendation is the decision.

1. **Item 2a, empty request body:** an empty but non-null `Content` sends an empty body in Elsa 4, as in Elsa 3.
2. **Item 2b, object content as JSON:** object `Content` with a JSON content type, bound through the `JsonString`
   conversion, counts as faithful: the same JSON value, though escaping may differ.
3. **Item 6a, `ParsedContent`:** converts to a `ResponseBody` capture with a `Json` conversion, plus a behaviour
   warning. The question was put for the Object-typed capture (the designer default); String captures are not covered
   and stay refused until the spec decides them. The warning says plainly that an empty response or a body that is not valid JSON now faults the capture,
   where Elsa 3 returned `null` (empty body), the text (text responses; XML faulted for an Object capture) or a file
   (other content types); and that a JSON body served under a non-JSON content type is now parsed, where Elsa 3 gave
   the text or a file.
4. **Item 8, `Authorization`:** split. A script value is folded into `RequestHeaders` (option A). A literal token is
   refused, with guidance to move the credential to an http connection (option B). The current behaviour, which drops
   the value with only a warning and loses the credentials, goes away. Item 9's warning follows: it is raised only
   when a script `Authorization` is folded in and Elsa 3 validated it.

The spec "Send HTTP Request parity" applies these decisions.
