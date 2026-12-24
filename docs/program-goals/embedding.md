# Fixed-tenant embedding

- **Status:** Active; owner authorization, 11 November 2026. Confirmed as GA scope on 3 December 2026.
- **Area:** Workflow backend, developer experience, host integration and selectable Studio experiences in ASP.NET Core.
- **Steward:** Sipke (product and architecture decision owner). Implementation is owned by the claimed leaves.
- **Program and decision register:** [#4132](https://github.com/elsa-workflows/elsa-foundation/issues/4132).

## Purpose and scope

An existing ASP.NET Core application can define, publish, execute and inspect workflows in-process. The
[owner's GA decisions](https://github.com/elsa-workflows/elsa-foundation/issues/4132#issuecomment-7379245975)
cover fluent `AddElsa` registration, host-owned authentication and explicit Elsa authorization, natural host DI,
host-configured persistence on the four GA relational providers, host-controlled migrations and startup,
opt-in backend routes and independently selectable embedded workflow authoring and operations. A separately
hosted Studio remains optional. Scenario-based NuGet packages and a tested reference application establish the
developer path.

The [four design answers](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7423741697)
and [integrated handoff](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7424819207)
record the middleware and schema initialization direction. The existing [design PR #4157](https://github.com/elsa-workflows/elsa-foundation/pull/4157)
must be reconciled with that scope and with the tenancy contract through the applicable review and CI gates.

Full in-process Studio hosting, multi-tenant embedded hosting, separate third-party provider APIs and
database-per-tenant hosting are outside the GA commitment.

## Active objectives and sequencing

- Align #4157, #4152 and the fixed-tenant contract in [multi-tenancy #4131](multi-tenancy.md); use one `AddElsa`
  entry point through the simplification program's #2570.
- Deliver the embedded backend through #4148–#4153, reusing activity registration #2587 and code-first
  workflow running #2590; qualify host service lifetimes, authentication, permissions and startup control.
- Deliver selectable embedded authoring and operations through the existing program's Studio work, sharing
  workflow contracts and package composition with #5800. Extend the existing reference application and docs
  #4154–#4155 to demonstrate the actual scenario packages and supported provider configurations.

[ADR 0080 D0](../adr/0080-elsa-4-simplification-decisions.md#d0--focus) records activation and sequencing.
The program issue owns the detailed delivery and acceptance records. Coordinate with the existing kernel,
tenancy, identity and release owners; no separate implementation lane is created by this goal record.

## Completion conditions

Complete when a fresh ASP.NET Core reference application using the packaged backend and selected UI packages
can author, publish, run and resume a workflow after restart with the host's own authentication and services.
Demonstrate the fixed tenant, host-controlled initialization and readiness, mounted authoring and operations,
optional separate Studio connectivity, and explicit route selection. Qualify the supported configurations
on all four relational providers and preserve existing Workbench and Foundation.Host behavior, with reviewed and merged changes,
resulting-main evidence and qualification against the release candidate.
