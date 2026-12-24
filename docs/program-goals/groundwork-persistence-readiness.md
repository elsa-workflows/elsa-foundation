# Groundwork Persistence Readiness

Status: completed and superseded; historical record only.

Area: provider-neutral persistence framework / Elsa validation bridge.

Steward(s): Joey plus active architects/agents.

> **Current policy:** [ADR 0073](../adr/0073-ef-core-is-the-only-first-party-persistence-family.md)
> makes EF Core the only first-party persistence implementation family, removes MongoDB, and
> retires every performance measurement, timing, budget, and gate. No work should be scheduled from
> the historical Groundwork scope, objectives, or roadmap below. The active owner is
> [EF Core Persistence](ef-core-persistence.md).

## Purpose

Create a focused coordination bucket for extracting the Persistence vNext idea into Groundwork, a generic provider-neutral persistence framework that is validated inside Elsa Foundation before it moves to a standalone repository.

This bucket keeps generic Groundwork framework work separate from Elsa-specific persistence migrations and from workflow runtime hot-path decisions.

## Historical Scope (superseded)

- Groundwork product boundary, package map, and extraction readiness.
- Provider-neutral storage manifests, storage units, workload classification, provider capability reports, materialization plans, and schema history.
- Portable document storage and declared-index query semantics.
- Provider packages for SQLite, SQL Server, PostgreSQL, and MongoDB.
- Elsa bridge/integration work that validates Groundwork through real Elsa stores.
- Runtime-defined entity storage once the generic document/index contract is proven.
- Physicalization and performance evaluation.
- Runtime-store go/no-go evaluation where Groundwork may or may not be appropriate.

## Historical Exclusions

- Moving Groundwork to a standalone repository before Elsa validation proves the boundary.
- Treating workflow runtime hot paths as automatic Groundwork migrations.
- Folding queues, execution logs, outbox records, timers, or distributed locks into ordinary document storage without benchmark evidence.
- Adding Elsa domain concepts to generic Groundwork packages.
- Replacing existing Elsa persistence paths without an opt-in migration plan.

## Historical Completed Objectives

1. Complete [Groundwork Persistence Foundation](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/203-groundwork-persistence-foundation/plan.md) as the G0 product-definition slice.
2. Complete [Groundwork Core Manifest And Planner Kernel](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/204-groundwork-core-manifest-planner/plan.md) as the G1 implementation slice.
3. Complete [Groundwork SQLite Document Store](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/205-groundwork-sqlite-document-store/plan.md) as the G2 provider validation slice.
4. Complete [Groundwork Elsa Bridge](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/206-groundwork-elsa-bridge/plan.md) as the G3 opt-in Elsa validation slice.
5. Complete [Groundwork SQL Server And PostgreSQL Providers](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/208-groundwork-relational-providers/plan.md) as the G4 relational provider slice.
6. Complete [Groundwork MongoDB Provider](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/209-groundwork-mongodb-provider/plan.md) as the G5 document-provider slice.
7. Complete [Groundwork Runtime-Defined Entities](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/210-groundwork-runtime-entities/plan.md) as the G6 runtime-defined business data slice.
8. Complete [Groundwork Physicalization And Performance](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/211-groundwork-physicalization-performance/plan.md) as the G7 provider-optimization slice.
9. Complete [Groundwork Runtime Evaluation And Hardening](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/212-groundwork-runtime-evaluation-hardening/plan.md) as the final go/no-go slice.
10. Preserve the original Persistence vNext roadmap by mapping each slice to a Groundwork-first execution slice.
11. Defer runtime hot-path migration until benchmark and concurrency evidence exists.

## Linked Surfaces

- [EF Core Persistence current replacement goal](ef-core-persistence.md)
- [Zero-EF Persistence historical successor goal](zero-ef-persistence.md)
- [Groundwork Persistence Foundation spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/203-groundwork-persistence-foundation/spec.md)
- [Groundwork Persistence Foundation plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/203-groundwork-persistence-foundation/plan.md)
- [Groundwork boundary contract](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/203-groundwork-persistence-foundation/contracts/groundwork-boundary.md)
- [Groundwork roadmap slices](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/203-groundwork-persistence-foundation/contracts/roadmap-slices.md)
- [Groundwork Core Manifest And Planner Kernel spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/204-groundwork-core-manifest-planner/spec.md)
- [Groundwork Core Manifest And Planner Kernel plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/204-groundwork-core-manifest-planner/plan.md)
- [Groundwork SQLite Document Store spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/205-groundwork-sqlite-document-store/spec.md)
- [Groundwork SQLite Document Store plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/205-groundwork-sqlite-document-store/plan.md)
- [Groundwork Elsa Bridge spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/206-groundwork-elsa-bridge/spec.md)
- [Groundwork Elsa Bridge plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/206-groundwork-elsa-bridge/plan.md)
- [Groundwork SQL Server And PostgreSQL Providers spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/208-groundwork-relational-providers/spec.md)
- [Groundwork SQL Server And PostgreSQL Providers plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/208-groundwork-relational-providers/plan.md)
- [Groundwork MongoDB Provider spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/209-groundwork-mongodb-provider/spec.md)
- [Groundwork MongoDB Provider plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/209-groundwork-mongodb-provider/plan.md)
- [Groundwork Runtime-Defined Entities spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/210-groundwork-runtime-entities/spec.md)
- [Groundwork Runtime-Defined Entities plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/210-groundwork-runtime-entities/plan.md)
- [Groundwork Physicalization And Performance spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/211-groundwork-physicalization-performance/spec.md)
- [Groundwork Physicalization And Performance plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/211-groundwork-physicalization-performance/plan.md)
- [Groundwork Runtime Evaluation And Hardening spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/212-groundwork-runtime-evaluation-hardening/spec.md)
- [Groundwork Runtime Evaluation And Hardening plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/212-groundwork-runtime-evaluation-hardening/plan.md)
- [Groundwork host-configurable persistence feasibility report](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/groundwork-host-configurable-persistence-feasibility.md)
- [Groundwork closed-query capability spec](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/groundwork-closed-query-capability-spec.md)
- [Groundwork host-configurable runtime store POC spec](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/213-groundwork-host-configurable-runtime-store-poc/spec.md)
- [Groundwork host-configurable runtime store POC plan](https://github.com/elsa-workflows/elsa-foundation/blob/c5867ade28bbe93f340b7f883e6a112c172d2dd9/specs/213-groundwork-host-configurable-runtime-store-poc/plan.md)
- [Runtime Execution Seam](runtime-execution-seam.md)
- [Workspace Split Readiness](workspace-split-readiness.md)

## Historical Roadmap Notes (superseded)

- Historical status update: Groundwork moved to its own repository and Elsa consumed the unified
  `0.0.1-preview.72` package family. The former
  [Zero-EF Persistence](zero-ef-persistence.md) successor owned adoption, provider evidence,
  performance verdicts, host switching, and EF removal at that time. Current replacement ownership
  belongs to [EF Core Persistence](ef-core-persistence.md); this completed bucket is not an active
  implementation queue.

- G0 defines the product and planning boundary only.
- G1 adds generic Groundwork core/planner packages and tests before any Elsa store migration.
- G2 adds the first provider-backed portable document store using SQLite.
- G3 adds an opt-in Elsa bridge and validates a Secrets-like manifest through SQLite without replacing EF persistence paths.
- G4 adds SQL Server and PostgreSQL providers against the same portable document-store contract.
- G5 adds MongoDB native collections and declared indexes against the portable document-store contract.
- G6 adds an Elsa bridge runtime-defined entity mapping over portable document storage.
- G7 proves opt-in physicalization paths without making physical tables the runtime-defined entity default.
- G8 records runtime-store go/no-go decisions and preserves benchmark, concurrency, retry, and operational gates before any runtime hot-path migration.
- Post-G8 feasibility work can validate host-configurable Groundwork adoption for low-risk runtime store contracts while keeping hot-path stores behind explicit viability gates.
- Runtime continuation state remains benchmark-gated; operational streams remain specialized by default.
- Historical update: re-assessment against the live Groundwork confirmed its operational layer (Outbox, WorkQueue, Leases, UnitOfWork), closing the seven hot-path gaps the feasibility report had flagged. The original opt-in SQLite bridge has since expanded into the four-provider unified persistence family coordinated by the successor goal. See the [feasibility report](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/groundwork-host-configurable-persistence-feasibility.md) Update section.
- Update (universal provider, Option 2): the design lanes were taken off `IQueryable`/LINQ and rebuilt on provider-neutral, domain-specific read ports implemented by Groundwork. The obsolete generic Elsa command/query kernel and its EF Core adapters have since been removed; host decision remains that every Elsa lane runs on a relational or document provider selected once at the host. See the [Groundwork design provider implementation plan](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/groundwork-design-provider-implementation-plan.md) for the remaining provider work.

## Drift / Review Notes

- If work becomes mostly workflow runtime architecture, route it through [Runtime Execution Seam](runtime-execution-seam.md).
- If work becomes mostly repository extraction mechanics, route it through [Workspace Split Readiness](workspace-split-readiness.md).
- If a Groundwork rule becomes a general framework quality gate, move it to the constitution and leave a link here.

## Removal or Completion Conditions

Complete or pause this bucket when Groundwork has either moved to its own repository, been rejected as a generic extraction, or reached a stable Elsa-validated provider/document-store foundation with remaining work tracked in implementation-specific specs.
