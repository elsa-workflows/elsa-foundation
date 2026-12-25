# Expressions API

`Elsa.Expressions.Api` is the supported management-client projection of expression descriptors and selectable variable types. It exposes design-time metadata only; expression evaluation remains in the Expressions domain runtime services.

## Composition

Add `ExpressionsApiFeature` to the active shell. It depends on the `Expressions` feature, whose registries aggregate descriptor providers. Expression-language modules contribute descriptors through the core provider seams; the API does not maintain a second descriptor catalog.

The package has no dependency on `Elsa.Workbench` and can be composed directly by a custom host.

## Supported routes and authorization

- `GET /expressions/descriptors`
- `GET /expressions/variable-types`

Both routes require `expressions:read` or the shared wildcard permission. Authentication and
authorization use the shared Foundation Identity policy infrastructure exposed through standard
ASP.NET Core endpoint metadata.

## Extension points

See [EXTENSION_POINTS.md](EXTENSION_POINTS.md). Canonical API ownership is in the [domain-owned API spec](https://github.com/elsa-workflows/elsa-foundation/blob/a2d80de0ff6db876db2948edc91f6ac835a1543a/specs/220-domain-owned-apis/spec.md), and shared terminology is in the [Elsa glossary](../../../../docs/glossary/elsa.md).
