# Implementation Plan: Verify embedded operations and protected calls

**Specification** [1268](spec.md) · Provisional · 29 December 2026

## Summary

An embedded caller can use a protected operation with the same permissions as an HTTP caller. A maintainer can prove that installing Core alone does not require the web host, a database framework or a shell.

Evaluate project, package and framework references per target framework. Include implicit framework references, imported props and transitive runtime assets. Report the path to the forbidden dependency. Use restored assets and a clean, published consumer to catch dependencies that source scanning cannot see. Ignore development-only build tools only when they cannot flow to consumers. Never exempt an entire project.

On the initiative base, a literal scan of 41 Core projects finds these four paths to `Microsoft.AspNetCore.App`. Recalculate before implementation. Baseline only paths that still exist and reject a stale entry as well as a new edge. A removed path cannot return.

| Core | Path to web framework |
|---|---|
| Elsa.Foundation.Identity.Core | direct |
| Elsa.Http.Core | direct |
| Elsa.Foundation.Identity.ExternalAuthentication.Core | via Elsa.Foundation.Identity.Core |
| Elsa.Workflows.Runtime.Inspection.Core | via Elsa.Foundation.Identity.Core |

Production work moves the two ASP.NET authorization requirements out of `foundation/Identity/src/Core` and adapts their consumers. Remove each resolved path in the same change or coordinated integration. HTTP Core requires separate remediation. An exception is visible debt and cannot establish a clean headless installation.

Build a minimal rotation fixture with a declared partial contract, protected decorator, replacement, tenant context, call counter and an optional HTTP adapter. Test default, direct DI, optional feature composition and both replacement orders. Use actual compiler diagnostics for declaration failures. An isolated generator fixture can establish feasibility. If the production generator is unavailable, report that integration as pending and keep the production evidence separate. Keep pure decision evaluation as a control.

## Technical Context

Use .NET 10, existing architecture tests, compiler diagnostics and disposable package consumers. Run consumer checks outside the repository build imports with a clean package cache and only the ordinary .NET runtime installed.

[Research and trade-offs](research.md) · [Evidence model](data-model.md) · [Observable contract](contracts/verification.md) · [Verification walkthrough](quickstart.md)

## Constitution Check

Apply both the [framework](../../.specify/memory/constitution-framework.md) and [Elsa](../../.specify/memory/constitution.md) gate indexes and the [review checklist](../../docs/contributing/review-checklist.md). Framework §§2.1, 2.5, 2.6.7 and 2.21, Elsa §§E2.10 and E6. Preserve tenant and trusted caller boundaries, explicit operation declarations and stable feature identities. No database or production feature is needed to run the bounded fixture.

The existing base and the amended rules differ. The design assumes the amended decisions in [the roadmap](../../docs/initiatives/7679/kick-off.md). Recheck the cited sections and fixture expectations after those decisions merge. Keep current guards until the replacement proves both accepted and rejected cases. This proposal changes no runtime, public contract, schema, release process or UI.

## Project Structure

### Documentation (this feature)

The adjacent [specification](spec.md) defines acceptance. [Tasks](tasks.md) assign the work by story. Keep lasting guidance with its owning check when the feature is delivered.

### Source Code (repository root)

- `tests/Architecture/Tests/ArchitectureGuardTests.cs` and focused adjacent tests own dependency detection. Coordinate shared files before editing.
- `tests/Architecture/Fixtures/EmbeddedOperations/` holds disposable consumer and operation inputs. Keep invalid compilations outside production projects.
- `tests/Architecture/Tests/PermissionAuthorizationBoundaryTests.cs` and focused adjacent tests exercise protected calls. Compare expected outcomes with `modules/Secrets/tests/Tests/SecretsApiAuthorizationTests.cs` and `SecretsApiLifecycleContractTests.cs`. No production edits.

## Complexity Tracking

Use a bounded example with synthetic secrets and identities. This proposal defines verification and the feasibility experiment. It does not deliver a production generator, publish packages, change a real module, introduce a new UI or approve a production migration. Use established test and tooling projects. Document any necessary new boundary before creating it. Recheck the design against the same gates before integration.
