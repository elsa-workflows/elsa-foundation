# API Capabilities

Static declaration models, wire views, conflict type and thin [registration](../Core/ApiCapabilityRegistration.cs) live in `Elsa.Api.Capabilities.Core`. A domain that only advertises an API references that contract package. This module retains `AddApiCapability` and forwards moved types, preserving compiled callers and old assembly-qualified names. Catalog, authorization and HTTP implementation stay here; no second discovery mechanism is introduced.

`Elsa.Api.Capabilities` provides the supported management-client bootstrap for an active Elsa shell.
An authenticated `GET /capabilities` returns one caller-neutral document containing only the stable
contracts explicitly declared by the shell's active domain API features.

The distinction between an internal composition feature and a client-visible API capability is defined in
the [feature specification](https://github.com/elsa-workflows/elsa-foundation/blob/a2d80de0ff6db876db2948edc91f6ac835a1543a/specs/220-domain-owned-apis/spec.md). Capability IDs are stable public
promises; they are never inferred from CLR types, feature names, service registrations, or route discovery.

## Composition

Enable the `ApiCapabilities` shell feature. Supported domain API features depend on it and register their
static declarations while their shell services are composed. An omitted domain feature therefore contributes
neither endpoints nor a capability.

The endpoint is secured with `api-capabilities:read`. Its response intentionally contains no caller identity,
effective permissions, arbitrary module state, or rich editor bootstrap data. Clients must still satisfy each
domain endpoint's action-scoped authorization policy.

All advertised `href` values are relative to the active shell route base. A client resolves them against the
URL from which it loaded `/capabilities`; no declaration may assume a shell named `default`.

## Declaration rules

A declaration contains a stable capability ID, a positive major contract version, canonical link relations,
and a source feature ID used only for diagnostics. Link relations are unique within a declaration and links
must be shell-relative.

Equivalent duplicate declarations collapse deterministically. Incompatible declarations for the same
capability fail static shell service configuration, or fail dynamic document assembly if introduced by an
operational source. Capabilities and links are returned in ordinal order.

Operationally conditional links or capabilities belong in typed `IApiCapabilitySource` implementations. They
are evaluated in the active shell scope for each document, so changing operational availability does not
mutate static feature metadata. See [the extension-point catalog](EXTENSION_POINTS.md) for registration and
compatibility obligations.

A capability whose feature is dormant, waiting for a persisted-schema version to be finalized
([spec 182](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/182-dormant-features-until-finalization/spec.md), FR-007), is still advertised: its
source sets `DormantReason` on the declaration from the shared dormancy check's caller-neutral reason, and the
document carries `status: "dormant"` and that `reason` for it, so a client can explain a disabled control rather
than hide it. One dormant contribution marks the whole capability dormant. An available capability carries
neither member, so a document with nothing dormant is unchanged.

The normative wire shape and multi-shell examples live in the
[management API contract](../../../../../tests/Architecture/Tests/Baselines/management-api.openapi.yaml) and
[quickstart](https://github.com/elsa-workflows/elsa-foundation/blob/a2d80de0ff6db876db2948edc91f6ac835a1543a/specs/220-domain-owned-apis/quickstart.md).
