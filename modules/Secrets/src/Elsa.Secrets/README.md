# Secrets

Stores secrets per tenant, encrypts them, serves them over REST and resolves them for workflows. Values go in and never come out over HTTP.

## Where to find what

| Folder | Holds |
|---|---|
| `Management/<Operation>/` | One operation each, such as `Rotate/`: `RotateSecretEndpoint.cs` is the HTTP edge, `RotateSecret.cs` the rule |
| `Management/` | What the operations share: `SecretEditor` loads, changes, saves and audits a secret |
| `Attention/`, `Expressions/` | Expiry alerts and the `Secret` expression type |

[Secrets Core](../Core/EXTENSION_POINTS.md) owns resolution, encryption, storage, type and scope registries, name validation and auditing.
The host supplies the authenticated actor. `ISecretManager` supports creation, lookup, rotation and deletion for existing integrations.

## Record identity

Creation allocates the ID once. A read keeps the stored ID. A missing, null or blank ID is invalid.
Secrets uses an 11-character compact ID because the SQL Server key combines the tenant, normalized
name and ID of a deleted record within 450 characters. The application’s default ID format stays independent.
The allocator uses the host’s `ISystemClock` when available. The operation’s `TimeProvider` controls business
timestamps and expiry, including simulated dates before the compact ID epoch.

## Features

- `Secrets` registers the services, without any HTTP endpoint.
- `SecretsApi` adds the REST endpoints and the permission catalog. A host without CShells registers the same services and calls `new SecretsApiFeature().MapEndpoints(app, app.Environment)`.
- `SecretsAttention` reports secrets that expire.

## HTTP surface

| Method | Route | Permission | Purpose |
|---|---|---|---|
| GET | `/secrets` | `secrets:read` or `*` | List tenant-visible secret metadata. |
| POST | `/secrets` | `secrets:write` or `*` | Create a secret and return safe metadata. |
| GET | `/secrets/descriptors` | `secrets:read` or `*` | Discover supported types, stores, and advisory contributed scope suggestions. |
| POST | `/secrets/picker` | `secrets:read` or `*` | Query bounded picker metadata. |
| GET | `/secrets/{name}` | `secrets:read` or `*` | Read one tenant-visible metadata record. |
| PUT | `/secrets/{name}` | `secrets:write` or `*` | Update metadata; the route name is authoritative. |
| DELETE | `/secrets/{name}` | `secrets:delete` or `*` | Delete a secret. |
| POST | `/secrets/{name}/revoke` | `secrets:delete` or `*` | Revoke a secret. |
| POST | `/secrets/{name}/rotate` | `secrets:update-value` or `*` | Rotate sensitive value material. A revoked secret becomes active again with the new value; its earlier versions stay revoked. |
| POST | `/secrets/{name}/test` | `secrets:test` or `*` | Test availability and return a safe result. |

Revoking is not final: rotating a revoked secret supplies a new value and makes it active again, and needs only `secrets:update-value`.

All routes use the Foundation Identity policy provider and evaluator. The module catalogs `secrets:read`, `secrets:write`, `secrets:update-value`, `secrets:delete`, `secrets:test`, `secrets:use`, `secrets:import`, and `secrets:export`. None of them implies another, so a writer who also reads needs both `secrets:write` and `secrets:read`. The administrative wildcard remains a grant and is not cataloged as a module permission.

## Tenant and disclosure boundaries

The authenticated normalized principal's tenant claim is authoritative for every data route. A request body cannot select a tenant or override a route name. Descriptor discovery intentionally remains tenant-independent for compatibility. Scope suggestions are static metadata for a guided picker; they are not an allowlist, tenant boundary, or permission rule. Callers may continue to create secrets with any optional scope string.

Responses expose metadata only. Raw values, configuration keys, protected payloads, and provider-private details must not appear in responses, errors, headers, OpenAPI response schemas, or audit records.
