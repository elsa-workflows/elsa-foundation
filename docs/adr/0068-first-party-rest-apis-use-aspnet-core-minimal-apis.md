---
status: accepted
date: 2026-08-25
decision_context: Endpoint framework spike #1329, program slice #1343, the endpoint-class rollout (PR #1417) and the API restructure, decided by Sipke Schoorstra
---

# First-party REST APIs use ASP.NET Core Minimal APIs through endpoint classes

One record for how first-party REST APIs are built. It replaces ADRs 0068, 0070 and 0071; where a
section came from one of the latter two it says so.

## Context

The APIs were split between FastEndpoints, with process-global discovery and its own permission
matching, and Minimal APIs. A spike showed both can share Foundation Identity's evaluator, and that
FastEndpoints kept collectible assembly contexts rooted (0 of 3 collected). FastEndpoints has since
been removed.

## Decision

### Authoring (was 0071)

- ASP.NET Core Minimal APIs are the model for every first-party REST API: Elsa modules,
  CShells/Nuplane management components and application roots.
- Each operation is one endpoint class that declares its route by attribute, refines metadata in
  `Configure` and handles the request in `HandleAsync`. The base classes come from
  [ValenceWorks.MinimalEndpoints](https://www.nuget.org/packages/ValenceWorks.MinimalEndpoints).
- A module maps its own classes inside its own explicit composition call, conventionally
  `Map<Module>Api(IEndpointRouteBuilder endpoints)`. It needs no Elsa-specific endpoint builder.
- The endpoint library, and any shared Elsa endpoint layer, obeys these. Changing one returns here:
  1. No process-global discovery and no static registry. Nothing found is kept beyond the endpoint
     generation.
  2. No framework static holds a reference to a consumer type. Caches keyed by contract type are
     weak-keyed or generation-scoped.
  3. Handlers publish as a bare `RequestDelegate`, so no handler metadata is retained by API Explorer.
  4. Every mapping call returns `IEndpointConventionBuilder`. Authorization, filters, CORS, rate
     limiting, caching and results stay ASP.NET Core's. No parallel result, validation or binding
     stack beyond what rule 3 forces; the binder is narrow and throws on shapes it does not support.
  5. Metadata lifetime validation runs as the last convention and fails closed. Turning it off takes
     an explicit suppression call.
- Where developer experience and unload safety conflict in that library, unload safety wins.
- The shared Elsa layer holds only what must be consistent across owners: permission and
  [security-disposition](../glossary/elsa.md) metadata, route ownership metadata, ProblemDetails,
  validation and OpenAPI conventions proven by at least three consumers, and the guards for them.
  Prefer a little repetition over an abstraction that renames an ASP.NET Core primitive.
- Elsa owns, outside the library: authorization (`RequirePermissionAttribute`), endpoint ownership and
  security-disposition metadata, mediator dispatch, and the wire-visible
  `{Owner}Endpoints{Operation}` operation identifiers.

### Security and ownership

- Every endpoint carries immutable [route ownership metadata](../glossary/elsa.md): `OwnerKind`
  (`Host`, `Module` or `DynamicShell`), `OwnerId`, and for `DynamicShell` only, `ShellId` and
  `Generation`. It is available in endpoint `Metadata` before publication. Display names and paths
  are not identities.
- Every endpoint has exactly one [security disposition](../glossary/elsa.md), inspectable with its
  `Kind`, `OwnerId` and enforcement reference:

| Disposition | Requirement |
|---|---|
| Permission protected | Standard authorization metadata for a Foundation Identity policy. The module contributes the permission definitions; Identity owns policy resolution, implication, wildcards, claims, evaluators and resource handlers |
| Intentionally public | Anonymous-access metadata plus a category and a non-empty reason. `AllowAnonymous` alone is not enough |
| Host credential | Host-control authentication. A host-management key is not a user permission |
| Host policy | Workflow-authored or integration routes using ASP.NET Core authorization. Names the policies, or none for "authenticated through the default policy"; never invent a policy name. Ordinary module permissions must not use this |

- Authentication yields a normalized principal before authorization. Endpoint mappings declare
  requirements; they never match permission claims or hide rules in path middleware.

### Compatibility

Changing how endpoints are built is not an API redesign. Before a change of that kind, tests pin
routes and methods, binding, JSON names and shapes, status codes, ProblemDetails, headers, content
types, pagination, filtering, streaming framing and consumed OpenAPI. Business validation stays in
services. Streaming keeps cancellation, backpressure, framing, heartbeats, resume and cleanup; a
shared streaming helper needs three consumers. REST with JSON is not reopened here.

### Specialized surfaces

- **Host control** uses a server-side credential ([ADR 0037](0037-studio-management-bridge-keeps-host-management-key-server-side.md)).
  The browser-facing Studio bridge is permission protected; the call behind it is credential protected.
- **Workflow-authored HTTP endpoints** are a runtime publication model, not module mappings. They
  publish with ownership and disposition metadata and join collision checks. A request executes
  against the shell generation and service provider recorded at publication. A candidate set is
  validated and published atomically; rejection keeps the previous generation, and bound requests
  drain on theirs.
- **Dynamically unloadable endpoint modules** map explicitly and need repeatable collectible
  `AssemblyLoadContext` evidence.
- MVC and third-party endpoint authoring are out of scope.

### Contracts and unloading (was 0070)

- A module's wire contracts ship in the same assembly as its endpoints. A separate `*.Api` project
  exists only where the rest of the domain must run without ASP.NET Core
  ([ADR 0103](0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md)). There are no
  `*.Api.Core` projects and no type forwards.
- First-party REST modules are therefore **not unloadable**: API Explorer retains contract types for
  the host's lifetime. Enabling and disabling a feature still adds and retires routes and OpenAPI
  operations through `AddDynamicEndpointApiExplorerRefresh()`.
- Mappers that call `RequireStableEndpointMetadata()` keep it; its checks on metadata objects, delegates,
  transformers and serializer artifacts still apply.
- A module's contract tests list its wire contracts and its other public types in the contract
  namespaces, so every new public type is classified on purpose.
- Unloadable third-party contracts are unsolved
  ([#1414](https://github.com/elsa-workflows/elsa-foundation/issues/1414)). No production code creates
  a collectible load context today.

## Alternatives considered

- Keeping FastEndpoints: two authorization paths, process-global discovery, and it cannot unload.
- Replacing every route at once: unbounded contract risk.
- Another third-party endpoint library: none guarantees unloadability or exposes the lifetime seam.
- Authorization in path middleware: paths are not ownership boundaries and requirements become
  invisible.
- Forcing workflow-authored routes into static module mapping: their routes are runtime data.
- Separate stable `*.Api.Core` contract assemblies (ADR 0069): four coupled build mechanisms per
  module, to protect an unloading capability no host used and third parties could not use.
