# Implementation Plan: Verify the whole backend and document remaining findings

**Specification** [1269](spec.md) · Provisional · 29 December 2026

## Summary

A reviewer can distinguish a safe change from an incomplete backend review. A release coordinator can locate unresolved findings, their owners and evidence on the integrated revision without relying on counts of changed files.

Build the inventory from tracked paths at each revision, then reconcile solution membership, test tiers, projects, shared build inputs and non-project scripts. Account for tracked files outside known roots. Classify generated code, migrations and fixtures separately. They remain visible for contract and provider review. Keep Studio consumers distinct from backend assemblies.

Consume the layout and embedding checks without reimplementing their policies. In change mode select affected paths and their consumers. In full mode bypass diff-based selection and include the whole current inventory. Supply revision-bound attestations for risks that require execution or human review. Keep missing, skipped and failed evidence distinct. The independent stored-contract check owns JSON, enum, alias, activity and executable-hash comparisons.

Prove the report with a small two-revision fixture. Run one real full inventory as a diagnostic after integration. Existing production findings flow to the delivery program. A functioning checker can be verified while its production report still contains open work. Never relabel that report clean.

For removed tests, compare old and new test identities before evaluating evidence. Reconcile simple moves first. Accept a group only if its list covers the removals and its proof covers every distinct failure mode. Report an uncovered removal or provider case by name. Do not generate individual forms for retained tests.

The full inventory and its production evidence can finish after the Secrets reference. The initiative’s checks still follow the agreed branch and landing process. No new prerequisite is imposed on the reference module.

## Technical Context

Use Python 3.14 and the repository’s existing checks and test results. Read Git trees for the requested revisions. Keep generated evidence outside the tracked source tree. No service, database, new package or permanent manually maintained project list.

[Research and trade-offs](research.md) · [Evidence model](data-model.md) · [Observable contract](contracts/verification.md) · [Verification walkthrough](quickstart.md)

## Constitution Check

Apply both the [framework](../../.specify/memory/constitution-framework.md) and [Elsa](../../.specify/memory/constitution.md) gate indexes and the [review checklist](../../docs/contributing/review-checklist.md). Framework §§2.16, 2.21 and 2.23 and Elsa §E6. Retain required database and runtime evidence. Cite affected Studio journeys in this repository. Check generated clients, API baselines and host composition when their inputs change. No new release authority or production acceptance by the inventory tool.

The existing base and the amended rules differ. The design assumes the amended decisions in [the roadmap](../../docs/initiatives/7679/kick-off.md). Recheck the cited sections and fixture expectations after those decisions merge. Keep current guards until the replacement proves both accepted and rejected cases. This proposal changes no runtime, public contract, schema, release process or UI.

## Project Structure

### Documentation (this feature)

The adjacent [specification](spec.md) defines acceptance. [Tasks](tasks.md) assign the work by story. Keep lasting guidance with its owning check when the feature is delivered.

### Source Code (repository root)

- `tools/ci/backend_coverage.py` and `tools/ci/test_backend_coverage.py` are proposed entry points for selection, reconciliation and report tests. Reuse `tools/ci/local_tests.py` and `tools/ci/test_tiers.py` for test evidence.
- Consume the layout and embedding suites and the independent stored-contract report. Coordinate any CI workflow edits with their owners.
- Keep the reproducible walkthrough in `docs/contributing/backend-conventions.md` and link from `docs/contributing/review-checklist.md`. Store run-specific proof with the change.

## Complexity Tracking

Scope covers verification and guidance. The real backend rollout, production Secrets sign-off, Studio changes, final API baselines, candidate and endurance qualification stay with their respective delivery owners. Use established test and tooling projects. Document any necessary new boundary before creating it. Recheck the design against the same gates before integration.
