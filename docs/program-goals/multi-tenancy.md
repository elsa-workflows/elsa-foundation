# Multi-tenancy

- **Status:** Active; owner authorization, 11 November 2026. Confirmed as GA scope on 3 December 2026.
- **Area:** Tenant identity and administration, provider-neutral persistence isolation, workflow publication and execution.
- **Steward:** Sipke (product and architecture decision owner); Codex coordinates the program. Implementation is owned by the claimed leaves.
- **Program and decision register:** [#4131](https://github.com/elsa-workflows/elsa-foundation/issues/4131).

## Purpose and scope

Many tenants can operate Elsa in one host and shared database, each with independent workflow state,
authorization and execution history. The [owner's GA scope](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7362914883)
includes host-wide identity with tenant memberships and switching, basic tenant administration and routing,
host-owned shared workflow definitions and their Elsa 3 import, and qualification on SQLite, PostgreSQL,
SQL Server and MySQL. The fixed-tenant embedding host consumes the same contract.

The [four design answers](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7423741697)
and [integrated handoff](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7424819207)
record scope binding, switching and shared-definition resource ownership, and the existing review
and implementation dependencies. The tenancy ADR remains in [PR #4156](https://github.com/elsa-workflows/elsa-foundation/pull/4156)
until the revised text completes applicable review and CI. The [kernel tenancy design](../architecture/tenancy.md)
is a shared dependency.

Database-per-tenant, a public third-party persistence provider API, cross-tenant support sessions, per-tenant
authentication configuration, quotas, fairness, metering, billing, tenant deletion and data export are deferred.

## Active objectives and sequencing

- Reconcile ADR #4156 and tenant-aware identity #4145 with the owner decisions and the existing parity program #2771.
- Implement the binding, tenant catalog and store contract through #4136–#4141; qualify tenant isolation through
  #4142–#4144, using #6252 for SQLite/PostgreSQL receipt mapping and existing provider owners under #6253 for
  SQL Server/MySQL qualification.
- Coordinate host-owned definition publication and Elsa 3 import with the existing #3052 initiative; coordinate
  fixed-tenant resolution and host authorization with [embedding #4132](embedding.md).

[ADR 0080 D0](../adr/0080-elsa-4-simplification-decisions.md#d0--focus) records activation and sequencing.
Reuse the existing work under [the kernel program](clean-slate-kernel.md) and [identity parity](elsa3-parity.md).
The program issue owns the evolving acceptance and issue/PR links. The registry records direction and ownership.

## Completion conditions

Complete when the agreed GA tenant administration, publishing, execution, restart/resume and inspection journeys
are qualified on each of the four relational providers, including isolation, tenant switching and shared-definition
version pinning, with reviewed and merged changes and resulting-main and packaged-candidate evidence.
The fixed-tenant contract must support the embedded host journey. No deferred capability is required for closure.
