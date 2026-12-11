# Implementation Plan: Send HTTP Request parity

**Spec**: [spec.md](spec.md) | **Branch**: `agent/claude/3052-send-http-request-parity` | **Base**: `initiative/3052-elsa3-to-elsa4-conversion`

## Summary

Two small Elsa 4 runtime changes to `Elsa.Http.SendHttpRequest` (string-or-array request headers; a non-null empty
`Content` sends a body), then converter changes in the Elsa 3 map entry, the normalizer and value-flow lowering: carry
header maps, fold a JavaScript `Authorization` into `RequestHeaders`, carry computed text content and wrap object
content as JSON text, convert `ParsedContent` captures into `ResponseBody` captures (with a `Json` conversion for an
untyped variable), and narrow two warnings.

## Technical Context

- C# / .NET, xunit only (no FluentAssertions).
- Elsa 4 activity: `extensions/Http/src/Activities/Activities/SendHttpRequest.cs`; header reader
  `extensions/Http/src/Activities/Serialization/HttpHeaderValuesJsonConverter.cs` (already used by
  `WriteHttpResponse.Headers`, #5803).
- Converter: `extensions/Elsa3/src/Mapping/ActivityMap/Elsa3BuiltInActivityMap.Entries.cs` (`SendHttpRequest(...)`),
  `Mapping/Conversion/Elsa3ActivityNormalizer.cs` (`ApplyRule`, `CheckContract`, `ApplyEntryWarnings`),
  `Elsa3ActivityNormalizer.MemberDefaults.cs` (`HttpRequestContent`), `Mapping/Services/Elsa3ValueFlowLowerer.cs`
  (`LowerOutputCapture`), `Mapping/Mappings/Elsa3ActivityToState.cs` (`TryGetArgument`).
- Elsa 3 reference: elsa-core 3.6.3 `SendHttpRequestBase.PrepareRequest`, `ContentWriters/*`,
  `HttpActivityExecutionContextExtensions.GetHeaders`.

## Design

### Elsa 4 runtime (FR-001, FR-008)

- `RequestHeaders` becomes `IDictionary<string, string[]>?` with `[JsonConverter(typeof(HttpHeaderValuesJsonConverter))]`;
  `AddHeaders` calls `request.Headers.TryAddWithoutValidation(name, values)`.
- `AddContent` returns only when `Content is null`.
- Tests in `extensions/Http/tests` (activity tests): several values per header, single string read, empty content sends
  `Content-Length: 0` with the content type, null content sends no body.

### Part 1 — headers and authorization (FR-002 … FR-007)

- The `RequestHeaders` rule switches from `SingleHeaderValue` to the response-header contract, renamed
  `HttpHeaderMap` (shared by `WriteHttpResponse.Headers` and `SendHttpRequest.RequestHeaders`). For request headers:
  a literal or static `Object` map becomes an `Object` expression in which one value stays one string and several values
  an array; an empty literal binds nothing; a JavaScript map becomes a script that parses a string result as JSON (a
  blank string: no headers), as Elsa 3 converted text to `HttpHeaders`; a Liquid map is refused; other expressions
  (a Variable) are carried. Value-flow lowering already declares the member's own type for a script declared
  `HttpHeaders`/`Object` on a dictionary member whose Elsa 4 shape fits (#5790), so `VF-IMP-008` disappears once the
  member is a string-array map. `SingleHeaderValue` and `TrySingleValueHeaders` are deleted.
- `Authorization` and `DisableAuthorizationHeaderValidation` become structure members read by a new node rewrite,
  `Elsa3HttpRequestAuthorizationRewrite` (it runs after the member rules, because it needs the converted
  `RequestHeaders`):
  - absent, null, blank literal → nothing;
  - JavaScript, or a Variable reading a workflow variable typed `String` or untyped (composed as
    `getVariable("<name>")`, which the expression rewriter converts like any variable read) → compose (below), set `RequestHeaders` to the composed `HttpHeaders` JavaScript expression, warn
    `HttpAuthorizationUseConnection` (reworded), and warn `AuthHeaderUnvalidated` unless
    `DisableAuthorizationHeaderValidation` is the literal `true`;
  - non-blank literal, Object, Liquid, a Variable outside the rule above, or a header map that is Liquid/Variable → refuse (`RemovedInputBound`
    family: new code `ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL` for the literal token, `ValueOutsideContract` for the
    unsupported source shapes) with the FR-006 guidance.
- Composed headers script (Elsa 3 JavaScript, so the expression rewriter converts host functions and variable reads):

  ```js
  (() => {
    const $elsa3Authorization = (() => { <authorization body> })();   // first: Elsa 3 declares Authorization before RequestHeaders
    const $elsa3Headers = <headers>;            // {} | JSON map text | the converted header-map script
    const $elsa3RequestHeaders = Object.assign({}, $elsa3Headers);
    if ($elsa3Authorization !== undefined && $elsa3Authorization !== null && String($elsa3Authorization).trim() !== '') {
      for (const $elsa3Name of Object.keys($elsa3RequestHeaders))
        if ($elsa3Name.toLowerCase() === 'authorization') delete $elsa3RequestHeaders[$elsa3Name];
      $elsa3RequestHeaders['Authorization'] = String($elsa3Authorization);
    }
    return $elsa3RequestHeaders;
  })()
  ```

  Bodies come from a shared helper extracted from the Switch rewrite's `TryModeScript`
  (`Elsa3JavaScriptBodies.TryReturningBody`: a trailing expression gets `return`, a trailing `return` stays, an empty
  script returns `undefined`, any other trailing statement is refused). Both sources are evaluated once, as Elsa 3
  evaluated each input once before the activity ran; scripts that only read values cannot tell the order apart.

### Part 2 — request body (FR-008 … FR-013)

`HttpRequestContent` in `CheckFocusedContract` (`CheckHttpRequestContent`). Elsa 3 stored every Content as `Object`, so the
declared type is not read; the literal content type picks Elsa 3's writer by exact media type:

- literal (empty included) -> carry;
- for every computed value, first: computed content type -> refuse; form -> refuse with its guidance (`application/octet-stream` is the JSON fallback:
  Elsa 3.6.3 never registers its binary writer);
- Liquid -> the template declared `String`; a Variable of a String workflow variable -> a String script reading it,
  otherwise refuse;
- an `Object` expression -> literal String holding the authored text (blank: typed null, no body);
- JavaScript for the JSON writer (also the fallback) -> String script: a string as is, null/undefined no body, else
  `JSON.stringify`;
- JavaScript for the text or XML writer (`text/plain`, `text/html`, `text/richtext`, `application/xml`, `text/xml`,
  `application/soap+xml`) -> String script: a string as is, null/undefined no body, else `throw` naming node, content type
  and kind; warning `ELS3-BEHAVIOUR-HTTP-CONTENT-TEXT-ONLY` (FR-011a).
- The absent/blank/null `ContentType` rules stay as they are.

### Part 3 — response reading (FR-014 … FR-018)

- `ParsedContent` rule: `ParsedContentCapture("ParsedContent", "ResponseBody")` (the `SemanticsChanged` kind with an Elsa 4
  key). The member pass looks the capturing memory id up among the workflow variables: untyped (`Object`, `Any`,
  `JsonElement`, `JsonNode`, `ExpandoObject`) → re-key to `ResponseBody`, tag the typed value with
  `"elsa4Conversion": "Json"` and raise new warning `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-JSON`; `String` → re-key to
  `ResponseBody` with no conversion and raise warning `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-TEXT` (FR-015, changed
  2026-12-07); any other type → refuse `MemberSemanticsChanged` with the FR-016 guidance. A capture into anything
  that is not a workflow variable (container variable, memory slot) is refused with `MemberSemanticsChanged` too.
  Lowering keeps the tag, because `CreateArgument` keeps the typed value's other properties.
- `Elsa3ActivityToState.TryGetArgument`: when the typed value carries `elsa4Conversion`, set
  `ArgumentState.Conversion = new AuthoredValueConversionRequest(AuthoredValueConversionMode.Json)`.
- `Result`: `Lost("Result")` gets `LostGuidance` with the FR-017 text.
- `HttpOutcomeSingle` (FR-018): `ApplyEntryWarnings` skips it unless the entry is the non-flow variant, the parent is a
  Flowchart, and one of the parent's connections has this node as source with port `Done`.

### Codes and docs (FR-019)

New: `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-JSON` (Patch), `ELS3-BEHAVIOUR-HTTP-CONTENT-TEXT-ONLY` (Patch),
`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL` (Patch). Reworded:
`HttpAuthorizationUseConnection`. Registered in `Elsa3MigrationCodeTable`, the diagnostic-code coverage test, the spec
236 diagnostic-code contract, and the Mapping README rows for SendHttpRequest.

## Testing

- `extensions/Elsa3/tests/Mapping`: new `Elsa3SendHttpRequestParityTests` covering each FR's converter branch; update
  existing tests whose expectations change (single-header refusal, content refusals, authorization warnings,
  ParsedContent refusal).
- `extensions/Http/tests`: activity tests for FR-001 and FR-008.
- Import integration (`extensions/Elsa3/tests/...Integration`): publish and run converted requests against a test
  endpoint: headers with several values, script header map with single strings, folded authorization, empty String body,
  Object script returning an object and returning a string, ParsedContent JSON response readable downstream, empty
  response faulting the capture.
- Migration fixtures regenerated in place where reports change.

## Risks

- Studio may store a cleared `Content` as `""`; with FR-008 that sends an empty `text/plain` body. To verify in Studio;
  if so, a follow-up issue (clear means unset).
- `JSON.stringify` of host objects in Elsa 4's JavaScript runtime: covered by the integration test.

## Constitution Check

No new extension points, features or packages. Duplication over dependency: the script-body helper is shared inside the
Elsa3 project only. xunit only. No ADR: the two Elsa 4 changes follow existing shapes before the first stable release.
