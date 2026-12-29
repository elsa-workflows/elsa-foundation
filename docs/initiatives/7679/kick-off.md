# Make backend capabilities easier to understand, use and maintain

A developer should be able to find secret rotation, call it in an embedded application and see
where permissions and persistence are enforced. The same operation must work over HTTP without
duplicating the business rules. Use this example to test the design before applying it elsewhere.

## Scope of this initiative

Agree the module boundaries, reconcile the constitutions and contributor guidance, and update the
checks that enforce them. Include a bounded rotation experiment and regression fixtures for the checks.
The [alignment agenda](2026-12-29-meeting-agenda.md) separates these decisions from delivery.

The [simplification program](https://github.com/elsa-workflows/elsa-foundation/issues/2559#issuecomment-8182194161)
owns production migration and integrated release evidence. Begin with the complete Secrets module.
Closing this initiative does not complete the 4.0 requirement. Cover Foundation, the engine, every
module, hosts, test infrastructure, samples, tooling and affected consumers before GA. Keep
implementation and tests together with each capability. Verify affected Studio journeys in this repository.

No new top-level layout, generic repository layer, mandatory mediator, solution-wide rewrite or
new release process is proposed. Keep shared execution machinery organized by concern. Group independent Runtime behavior by
capability. Include all engine and actor internals in the quality review.
[Actor Foundation](../../adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md) and
[engine persistence](../../adr/0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md)
keep their owners, dependency direction, atomic commits and schema controls.

## Decisions to amend

| Decision | Change to propose | Existing constraint or evidence |
|---|---|---|
| [ADR 0103](../../adr/0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md) | Retain capability names across Core and optional Api. Allow local organization inside a busy capability. Keep Secrets first and permit independent migrations after it passes. | The current rule puts an operation beside its endpoint, prohibits every technical folder and serializes every migration. |
| [ADR 0068](../../adr/0068-first-party-rest-apis-use-aspnet-core-minimal-apis.md) | Keep wire contracts with named endpoints. Preserve route ownership and security metadata. Distinguish disabling an API from unloading its assemblies. | [DecisionsApi](../../../modules/Decisions/src/Api/DecisionsApi.cs) maps 24 operations in one method. A published version must still be the same on retry. |
| [ADR 0080 D3 and D5](../../adr/0080-elsa-4-simplification-decisions.md#d3--internal-by-default) | Recognize meaningful service boundaries, including generated authorization. Use descriptive operation names. Keep the default implementation internal and preserve the public API review and rename windows. | [The interface check](../../../tools/ci/module_layout.py) can see implementations in source but cannot infer a generated protection boundary from a partial declaration. |
| [ADR 0095](../../adr/0095-decisions-owns-business-decision-semantics.md) | Keep ordinary compiler and evaluator defaults in Core with plain DI. | The original packaging rule allows only values and ports in Core. |
| One numbered amendment covering those decisions | Define the dependency, authorization, registration, persistence and test rules together. Reconcile [framework](../../../.specify/memory/constitution-framework.md) §§2.1–2.2, 2.5–2.6, 2.8–2.9, 2.17, 2.20–2.23 and [Elsa](../../../.specify/memory/constitution.md) §E6, then update the review checklist and Spec Kit templates. | The [Core guard](../../../tests/Architecture/Tests/ArchitectureGuardTests.CoreImplementationShape.cs) rejects ordinary services that implement their own domain contracts. The plan and task templates still suggest global technical folders. |

## What should prove the direction

1. **Secrets.** The [HTTP endpoint](../../../modules/Secrets/src/Elsa.Secrets/Management/Rotate/RotateSecretEndpoint.cs)
   and [manager](../../../modules/Secrets/src/Elsa.Secrets/Management/SecretManager.cs) call the operation separately.
   Exercise both through the protected service. A replacement must remain protected.
   Check denial before mutation, stale writes, cancellation, tenant isolation and redaction.
   [The permission matrix](../../../modules/Secrets/tests/Tests/SecretsApiAuthorizationTests.cs) excludes 401
   for the exact grant but would also accept 403. Require the intended outcome for each case.
2. **Decisions.** Resolve the compiler and evaluator through plain DI. Preserve
   [duplicate selection diagnostics](../../../modules/Decisions/src/Elsa.Decisions/DecisionsFeature.cs),
   [publication replay](../../../modules/Decisions/tests/Design/Tests/DecisionLifecycleTests.cs)
   and the wire error shape. Avoid introducing a protection layer around pure evaluation.
3. **Workflows and Activities.** Preserve effective operation IDs, permissions, generated clients and
   [composed host behavior](../../../tests/Architecture/Tests/DomainManagementApiCompositionTests.cs)
   as generic endpoint names are replaced. Keep runtime execution and design-time authoring separate.
4. **Regression value.** The [initial scan](https://github.com/elsa-workflows/elsa-foundation/issues/2559#issuecomment-8182439969)
   found 43 test methods in 15 groups of identical bodies. Different theory inputs, provider fixtures and
   handlers may exercise different failures. Every removal needs a surviving proof or a retired behavior.

## Proposed spec order

The handles below describe candidate specs. Reserve numbers when drafting. A spec starts implementation
only after its approved text and the decisions it uses have merged into the initiative branch.

| Handle | Depends on | Scope and exit proof |
|---|---|---|
| Layout checks | Capability, naming and dependency rules | Accept a local group such as `Management/Models`. Reject a project-wide `Models`, a misplaced namespace in a different capability, cross-capability access to private implementation and forbidden dependency edges. Test existing and newly added folders separately. |
| Embedding checks | Core, composition and authorization rules | Test a minimal service through ordinary DI and an optional API adapter. Reject undeclared operations, duplicate explicit selections and replacement bypasses. Keep ordinary single-implementation interfaces subject to review. Verify both direct and transitive dependencies. |
| Verification and guidance | Both preceding check suites and the test discipline rules | Exercise the checks on changed code and the whole backend. A previously untouched violating example must be visible to the full scan. Update contributor examples and document how to reconcile project moves and retained regression evidence. |

The first two specs can be designed independently. Give shared analyzer files and fixtures one writer.
A bounded feasibility experiment can inform either spec. It cannot become a production migration by default.
If a check needs the production authorization generator, define the dependency explicitly and prove the
check against a representative fixture first. Keep external package releases out of this branch.

## Delivery after the rules land

Integrate the Identity separation, architecture checks and stored-contract check before completing Secrets.
Treat a move that changes stored content as a data transition.
Apply the conventions to Secrets and verify a clean embedded installation, optional HTTP, provider behavior
and affected callers on integrated main. Then schedule independent capabilities in parallel where contracts
are stable. Shared consumers require a common verification plan. Overlapping edits require an explicit
handoff. Separate file moves, behavior changes and storage changes. Keep announced windows for broad renames
and project consolidation.

Respect the [actor handoff](https://github.com/elsa-workflows/elsa-foundation/issues/7553#issuecomment-8182308495)
and the [post-4.0 scope](https://github.com/elsa-workflows/elsa-foundation/issues/7553#issuecomment-8165973604).
Use the composed worker and store verification on four providers for 4.0. Leave the actor-only migrations,
standalone host and durable counter restart proof in [the follow-up](https://github.com/elsa-workflows/elsa-foundation/issues/7689).

Before the [release branch](../../contributing/releasing.md#before-the-release-branch), reconcile the full
project inventory, remaining findings and justified exceptions against the integrated revision.
Requalify changed packages, contracts, recovery paths and affected Studio experiences. A passing diff check,
a smaller project count or an open issue carrying only deferred work cannot determine readiness on its own.
