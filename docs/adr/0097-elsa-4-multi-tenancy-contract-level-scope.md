---
status: accepted
date: 2026-11-11
decision_context: Scope and direction confirmed by Sipke on 3–4 December 2026 in program #4131; owner accepted the reviewed ADR wording on 5 December 2026 in PR #4156.
---

# Elsa 4 multi-tenancy: contract-level scope and shared-store isolation

Status: accepted (owner, 5 December 2026), on [the exact reviewed revision of #4156](https://github.com/elsa-workflows/elsa-foundation/pull/4156#pullrequestreview-6201987957).
[Program #4131](https://github.com/elsa-workflows/elsa-foundation/issues/4131)
and [issue #4133](https://github.com/elsa-workflows/elsa-foundation/issues/4133) own delivery. The
[December 3 scope decisions](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7362914883),
[December 4 design answers](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7423741697)
and [integrated acceptance handoff](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7424819207)
replace the open owner-question table in the original proposal. Sipke is the sole architectural decision
owner for this GA track; Codex coordinates #4131 with the existing implementation owners. Technical
input is welcome; required independent Code Review, CI and branch protection continue to apply to delivery
and subsequent changes.

## Context and relation to other decisions

Elsa 4 supports multiple tenants in a host sharing a database, and a fixed-tenant embedded host that
uses the same contract. The [assessment #4123](https://github.com/elsa-workflows/elsa-foundation/issues/4123)
identified the provider-neutral persistence seam and work needed in the authoring, identity and execution
paths. The [kernel tenancy design](../architecture/tenancy.md) now supplies the execution-specific
invariants and acceptance cases. This ADR establishes the product-wide ownership and binding contract;
execution continues to use that kernel design and its existing owning contracts.

| Decision | Relationship |
|---|---|
| [ADR 0073 D2](0073-ef-core-is-the-only-first-party-persistence-family.md#d2--domain-contracts-remain-provider--and-persistence-neutral) | Unchanged. Tenant isolation belongs to domain-owned store contracts and access context; EF is the first-party durable persistence family. The supported GA engines are SQLite, PostgreSQL, SQL Server and MySQL. |
| [ADR 0085 D5/D6](0085-elsa-3-parity-identity-administration-and-scope.md) | The companion D6 amendment in this PR makes host-wide accounts and tenant membership distinct, and records the revised tenant-resolution scope. External identity links retain their scoped authorization semantics. Identity implementation and migration details belong to #4145 and the existing identity program #2771. |
| [ADR 0080 D0](0080-elsa-4-simplification-decisions.md#d0--focus) | #4135 recorded the activation and sequencing of both [multi-tenancy](../program-goals/multi-tenancy.md) and [embedding](../program-goals/embedding.md). The rest of ADR 0080 applies. |
| [ADR 0099](0099-clean-slate-execution-kernel.md) | Reuse the accepted kernel design. Existing kernel-generated opaque identities retain their own uniqueness semantics; tenant checks and tenant-qualified caller-chosen names follow the kernel tenancy page. Provider qualification uses #6252 and #6253. |

No constitution change is proposed. The glossary carries the meanings of persistence scope, tenant id,
and shell. The sibling embedding design [#4157](https://github.com/elsa-workflows/elsa-foundation/pull/4157)
consumes this ADR's fixed-tenant decision.

## (a) The invariant

### Decided

- The bound persistence scope is authoritative for each tenant-owned operation. One ordinary scope is
  established once for the operation and remains immutable for its service lifetime. An explicit tenant id
  carried by a domain object is verified against the bound scope.
- Tenant-owned store contracts enforce scope for reads, writes, keys, natural uniqueness and references.
  Caller-chosen names and operation identities are tenant-qualified; preserve the kernel's opaque generated
  identity exception and independently enforced ownership checks. The kernel remains the authority for its
  own storage encoding and execution contracts.
- Tenant isolation lives at the contract and access-context level. Provider implementations enforce the
  same semantics; EF global filters or other engine-specific features may provide defense in depth.
- Carry tenant ownership explicitly over asynchronous and durable boundaries, including ingress, child
  execution, timers, subscriptions, background work, recovery, projections and retention. Work requiring
  a tenant refuses when no valid scope is established. Shared host-owned records use a distinct ownership
  path, with explicit authorization, as specified in (e).
- In-memory stores exercise the same isolation contract; durable qualification requires the actual four
  supported relational providers and the default kernel.

### Proposed delivery

Reuse `PersistenceAccessContext`, scope source, runner and factory through #4136–#4141. Use the
#4142–#4144 conformance suite and architecture checks to verify the store contracts and installed hosts.
Existing host-level and privileged-purpose operations must be classified during the store audit so each
owning domain can establish the appropriate authorized context. Per-tenant processing establishes a fresh
operation scope for the named tenant. No implementation is asserted by this ADR.

### Deferred

Database-per-tenant composition, a general third-party persistence provider API and optional provider-specific
defense-in-depth features.

## (b) Vocabulary and lifecycle

### Decided

Use [persistence scope and tenant id](../glossary/elsa.md)
and [shell](../glossary/root.md) consistently. A CShells shell is a composition unit. Startup tasks run
once per shell; tenant-keyed work establishes a tenant context separately. One shell can serve many tenants.
A regular tenant identifier is required for tenant-owned data; host-wide ownership is distinct from tenant
ownership. The tenant catalog follows the identifier contract in the approved kernel tenancy design.

### Proposed delivery

Align glossary and misleading task documentation with these meanings. Use the existing scope runner for
per-tenant operation lifetimes instead of tying tenant visits to shell activation.

### Deferred

Public type renames and the topology choices of a future database-per-tenant deployment.

## (c) Resolution and tenant switching

### Decided

- The host configures a resolver strategy: hostname, path prefix, authenticated tenant claim or fixed tenant.
  Authenticated claim-based selection binds the validated tenant session. All other applicable configured
  indications must agree; unresolved or conflicting resolution refuses the operation. An authenticated claim
  conflicting with the configured host or path tenant receives HTTP 403. Anonymous workflow HTTP
  entry points are routed through the configured host or path strategy (or the fixed-tenant host).
- Resolve and authorize the selected tenant before entering a tenant-owned operation. Bind the context once
  at the request/application boundary. Downstream work consumes that context. Persist tenant ownership with
  work that resumes independently of the request.
- A host-wide account may have multiple tenant memberships. Switching tenant validates the target membership,
  preserves the user's existing sign-in and establishes a fresh authenticated tenant-bound session and a fresh
  persistence/service scope. No existing operation changes tenants mid-flight. Studio exposes the active tenant
  and supports explicit switching, using the same tenant-scoped authorization model.
- The host-auth bridge in #4152/#4153 and the fixed-tenant resolver in #4139 use this boundary. Tenant scope
  selection and permission evaluation are coordinated with the existing identity contracts.

### Proposed delivery

#4139 defines resolver/binder integration and refusals for unresolved, conflicting or unauthorized selection.
Use the existing identity addendum #4145 for session issuance and the account/membership contract; keep
transport details within the respective identity and embedded-host designs. Qualify configured hostname and
path routing with the tenant catalog and supported workflow routes. The host's authentication pipeline remains
responsible for authenticating the caller.

### Deferred

Additional resolver strategies beyond the chosen GA set, including a dedicated header strategy, and per-tenant
identity providers.

## (d) Administration and membership

### Decided

Host administrators manage tenant creation, update, active status, membership and routing, and host-owned
resources. Tenant-scoped roles and permissions govern tenant-owned operations. Host authority over catalog
and shared resources is distinct from authorization to inspect a tenant's execution data; tenant context and
membership/permissions still apply. A host-wide role does not imply tenant-wide data access.

### Proposed delivery

Use the existing identity and catalog work to implement host administration and tenant membership management.
Validate that administration and ordinary tenant operations follow their respective ownership and scope.

### Deferred

Cross-tenant support sessions (including the proposed support context in #838/#806), tenant deletion and
export, quotas, fairness, rate limits, metering and billing. A future authorized support operation establishes
its own fresh target scope for its lifetime; it does not rebind an existing operation.

## (e) Ownership of host and tenant data

### Decided

| Ownership | Examples |
|---|---|
| Host-wide | Host account identity, identity provider and OpenIddict configuration/tables, DataProtection keys, migration history per database, cluster membership and tenant catalog. Host-level activity types and templates. Host-owned shared workflow definitions and their immutable published artifacts. |
| Tenant-owned | Memberships and tenant-scoped grants/roles; tenant-owned workflow definitions and publications, workflow runs and execution state, journals and history, incident and user-task data, connections, secrets and other runtime resources. Extension data follows its owning domain contract. |

- Host administrators author and publish shared workflow definitions. Authorized tenants may discover and
  execute published host-owned definitions. Tenant users do not publish host-owned definitions. There is no
  wildcard tenant identity.
- Each run has one executing tenant. Pin the exact published definition and its published dependencies;
  publication of a new version affects future starts. The shared definition does not confer access to any
  other tenant's resources. A run resolves connections, secrets and configuration within the executing tenant
  only. State, history and operator actions remain tenant-owned.
- Elsa 3 tenant-agnostic workflow definitions can be imported under host ownership. Conversion, validation and
  unsupported-element or missing-resource findings remain with the existing converter initiative #3052.
- Host-level identity and OpenIddict remain host-wide. The identity program owns the actual account/membership
  representation and permission assignment. The D6 amendment records the model without requiring the
  current tenant-bearing identity storage fields to be retained in the same shape.

### Proposed delivery

Classify each advertised domain store and API as host-owned or tenant-owned according to its existing purpose.
Use explicit publication ownership and the existing exact-version runtime binding. Scope every runtime resource
resolution to the executing tenant. #4145 owns the identity representation, #4131 owns the cross-domain
contract and #3052 owns supported import conversion. Qualify authored and imported shared definitions across
multiple tenants, including a later publication while an earlier run is suspended.

### Deferred

Tenant-published sharing of definitions across tenants, cross-tenant runtime resource sharing, and per-tenant
identity-provider or OpenIddict stores.

## (f) GA provider scope and sequencing

### Decided

Shared-database tenant isolation is the GA baseline. SQLite, PostgreSQL, SQL Server and MySQL are all required.
Provider-neutral domain contracts remain the same. Embedded and Cluster hosting use the respective supported
compositions. Keep #6252's mapping of SQLite/PostgreSQL receipts and #6253's SQL Server/MySQL qualification
under the existing kernel/provider and release owners. Reuse the approved kernel tenancy cases, including
provider comparison semantics, in the four-provider qualification.

### Proposed delivery

Sequence tenant-aware identity, resolution, store audit and conformance alongside parity #2771. The registry
amendment #4135 establishes this program. The program issue's integrated handoff owns the detailed acceptance
slices, including two tenants independently authoring, publishing, starting, resuming and inspecting workflows
on each advertised provider and qualification against the packaged release artifacts.

### Deferred

Database-per-tenant as a later optional topology, schema-per-tenant, third-party persistence provider API,
MongoDB qualification, operational fairness/quotas, tenant deletion/export and cloud control-plane work.

## (g) Fixed-tenant embedding without internal identity stores

### Decided

The host configures one ordinary tenant id (`PersistenceScope.DefaultValue` / `default` unless configured
otherwise). The host's service scopes and durable background work use the same tenant ownership contract.
The fixed-tenant preset requires no tenant catalog or Elsa identity stores. Host authentication is the default;
Elsa permissions are explicitly configured and evaluated against the fixed tenant. The host owns its middleware,
services, persistence configuration and migration/startup lifecycle; #4157 records the integration shape.
Design, Publishing and Runtime operate under the fixed scope. Host-owned catalog records remain host-owned.

The original authoring activation issue #4158 was traced by #4146 and fixed by #4159. This is historical evidence
for the store boundary; qualification of the full embedded authoring journey remains required.

### Proposed delivery

Use the fixed-tenant scope source in #4139 and embedded preset #4148–#4150. Integrate host authentication and
permission evaluation through #4152/#4153. Share the same scope contract for request-driven and in-process
workflow operations. Use the reference app #4154 and packaged qualification to verify the backend, host service
lifetimes, and selectable authoring and operational experiences.

### Deferred

Multi-tenant embedding, database-per-tenant and full in-process Studio hosting. Optional connectivity to a
separately hosted Studio and independently mounted authoring and operations are in GA scope through #4132.

## Consequences

The existing program and implementation leaves own delivery. A design acceptance does not claim implementation
or provider qualification; the [integrated handoff](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7424819207)
sets the acceptance outcomes and [dependency reconciliation](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7424883701)
links the kernel, provider and composition owners. #4145 must reconcile the identity representation within the
owner-selected host-wide account model. #4157 aligns its host boundary with this ADR. No other programs or
parked capabilities are activated, and no technical quality, review or release gates are waived.

## Alternatives considered

- Use EF-only query filters or ambient tenant selection. Rejected because the contract must hold across
  provider implementations and asynchronous operation boundaries.
- Represent shared definitions as tenant-wildcard records or copy them into every tenant. Explicit host
  ownership preserves shared publication, version identity and tenant-owned execution.
- Rebind an existing service scope during a tenant switch. A fresh tenant session and operation scope
  preserve the established binding through the lifetime of every operation.
- Require a database or schema per tenant. A shared-database baseline is the agreed GA deployment model;
  database-per-tenant is deferred and schema-per-tenant is outside the selected scope.
- Introduce a separate provider SPI or per-tenant identity providers at GA. Existing store and host-wide
  identity contracts are sufficient for the selected release; these alternatives are deferred.
