# Implementation Plan: Validate capability layout and project dependencies

**Specification** [1267](spec.md) · Provisional · 29 December 2026

## Summary

A contributor can place an operation and its tests without copying a project-wide technical hierarchy. A reviewer can identify the exact new boundary violation even in a module that has older violations.

Resolve each tracked file against its nearest project and declared root namespace in each revision. Compute current findings before comparing the two sets. Map moves explicitly. After mapping each moved declaration, match on rule, corresponding symbol and offending value. Record the current owning project for reporting. Recompute the destination rules, including dependency direction, privacy and namespace. A project split cannot suppress a newly forbidden reference. A different namespace mismatch at the same path is new. Check current violations inside old groups individually.

Keep path and namespace checks in `tools/ci/module_layout.py`. Extend the existing architecture analyzer for cross-capability references where spelling alone loses information. Use declared symbol, accessibility, owning assembly and capability. Public endpoints remain transport entry points. Same-assembly internal access does not make an implementation a supported contract. Use an explicit supported boundary when visibility alone is ambiguous. Surface ambiguous cases for review.

Replace obsolete Core shape restrictions only alongside passing positive and negative fixtures. Keep existing project and provider prohibitions. The embedding suite owns framework and transitive package checks. Consume its verified protected-interface evidence or a bounded fixture until the integration exists. Never treat a partial keyword, generated filename or marker alone as proof.

Use positive fixtures for `engine/src/Elsa.Workflows.Engine/Turns`, `foundation/Actors/src/Actors/Ownership` and graph continuation logic organized by concern. Include the project-root `Models` and `Contracts` in `engine/src/Runtime/Graph` as pre-existing findings. Changing shared execution semantics is outside the layout check.

## Technical Context

Use the existing Python 3.14 layout comparison and .NET 10 architecture and analyzer tests. Keep path checks independent of a build. Use compiler symbols for claims about actual type use.

[Research and trade-offs](research.md) · [Evidence model](data-model.md) · [Observable contract](contracts/verification.md) · [Verification walkthrough](quickstart.md)

## Constitution Check

Apply both the [framework](../../.specify/memory/constitution-framework.md) and [Elsa](../../.specify/memory/constitution.md) gate indexes and the [review checklist](../../docs/contributing/review-checklist.md). Framework §§2.1, 2.2, 2.16, 2.21 and Elsa §E6. Test the narrowest owner and supported cross-project calls. Preserve the separate execution machinery in ADR 0103. A folder check cannot certify the safety of a rename. Refer stored identities to the existing owner.

The existing base and the amended rules differ. The design assumes the amended decisions in [the roadmap](../../docs/initiatives/7679/kick-off.md). Recheck the cited sections and fixture expectations after those decisions merge. Keep current guards until the replacement proves both accepted and rejected cases. This proposal changes no runtime, public contract, schema, release process or UI.

## Project Structure

### Documentation (this feature)

The adjacent [specification](spec.md) defines acceptance. [Tasks](tasks.md) assign the work by story. Keep lasting guidance with its owning check when the feature is delivered.

### Source Code (repository root)

- `tools/ci/module_layout.py` and `tools/ci/test_module_layout.py` own path classification and comparison.
- `tools/Analyzers/` and `tests/Architecture/Analyzers/Tests/` own semantic diagnostics and their fixtures.
- `tests/Architecture/Tests/ArchitectureGuardTests.CoreImplementationShape.cs` and `tests/Architecture/Boundaries/Tests/FolderBoundaryTests.cs` retain dependency and project safeguards. Coordinate changes in shared tests with the embedding suite.

## Complexity Tracking

Scope covers checks and fixtures. Renaming a real source type, changing persisted data, migrating a module or imposing capability folders on shared execution machinery is outside this proposal. Use established test and tooling projects. Document any necessary new boundary before creating it. Recheck the design against the same gates before integration.
