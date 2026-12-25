# Extension points — Http domain

The per-domain catalog (framework §2.22.1). Anchored at `Elsa.Http` — the composition root where `HttpFeature` registers its services.

---

## Replaceable single-implementation contracts

### `IHttpRequestBodyParser` *(Core — `Elsa.Http.Core`)*
- **Kind:** Replacement (single implementation, resolved by `GetService`; override by registering your own before `HttpFeature`).
- **Signature:**
  ```
  JsonElement? Parse(string? contentType, string body);
  ```
- **Register:** `services.TryAddSingleton<IHttpRequestBodyParser, MyParser>()` (register yours first — `HttpFeature` uses `TryAdd`, so an earlier registration wins).
- **Default impl:** `Elsa.Http` — `HttpRequestBodyParser` *(intra-domain)*. Stateless content-type dispatch: `application/json` / `text/json` / any `+json` suffix → parsed `JsonElement` (malformed → `null`, never throws); `text/*` → string element; unknown/absent content type or empty body → `null`. A `charset` (or other) parameter is tolerated.
- **Consumed by:** the `HttpEndpoint` activity (`Elsa.Activities.Http`) to derive its `ParsedContent` output from the raw `HttpRequestModel.Body` + the `Content-Type` header at execution time (spec 089 sub-unit C, research D6). Form content (`multipart/form-data`, `application/x-www-form-urlencoded`) does not reach the parser: `ParsedContent` is the request's form fields (`HttpRequestModel.Form`, `{}` when there are none), as in Elsa 3 (spec 1247 D5). Since #592 item 9 the parsed value is NOT persisted on the wire model — it is derived at the activity, so the durable stimulus payload carries the body once rather than the body plus a re-encoded copy. Null semantics (item 16): empty/unparseable → `null` (parser returns `null`), while an explicit JSON `null` body returns a present `JsonElement` of kind `Null`, so `object?` consumers distinguish "no content" from "explicit null".
- **Purpose:** turn an inbound body into a value a workflow can persist (ADR 0035/0036).

---

## Workflow routes: `IRouteTable` *(Core — `Elsa.Http.Core`)*

`IRouteTable` holds the routes that standalone HTTP triggers serve in one shell, on one node. `HttpFeature` registers one
table per shell. `Elsa.Workflows.Runtime.Http` fills it from the durable reservations, and the request middleware in
`Elsa.Activities.Http` asks it which route serves a request.

- Templates are relative to the workflow endpoints' base path (`HttpRoutePublicationOptions.BasePath`, set by the Activities HTTP feature).
- `Replace` swaps all routes at once. It refuses two routes for the same address and method, and a route at the address of
  an ASP.NET endpoint that this shell serves. Parameter names don't count: `orders/{id}` and `orders/{name}` are the same
  address. The message names both owners, and the table keeps its routes. Without a base path only the routes themselves are compared.
- `Match` picks the most specific route: a literal segment before a parameter, a parameter before a catch-all.

---

## HTTP endpoint behaviour contracts *(Core — `Elsa.Http.Core`)*

The `IHttpEndpointAuthorizationHandler` and `IHttpEndpointFaultHandler` contracts (with `AuthorizeHttpEndpointContext` and `HttpEndpointFaultContext`) live in `Elsa.Http.Core` so the request middleware in `Elsa.Activities.Http` and the default handlers in `Elsa.Workflows.Runtime.Http` share them without a cross-module edge — same placement logic as the `HttpEndpointRouting` routing vocabulary. Default implementations and override points are catalogued in [`Elsa.Workflows.Runtime.Http/EXTENSION_POINTS.md`](../Workflows/Runtime/EXTENSION_POINTS.md).

---

## Cross-references

- HTTP endpoint behaviour overrides (routes resolver, auth handler, fault handler): [`Elsa.Workflows.Runtime.Http/EXTENSION_POINTS.md`](../Workflows/Runtime/EXTENSION_POINTS.md).
- Repo-wide index: [`../../../../EXTENSION_POINTS.md`](../../../../EXTENSION_POINTS.md).
- Constitutional basis: §2.6.1 + §2.22.1.
