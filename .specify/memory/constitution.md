<!--
SYNC IMPACT REPORT — 10.0.0 -> 11.0.0 (2026-12-30)
MAJOR: ADR 0108 removes the mandatory template workflow. Re-pin framework v9.0.0. Apply both gate indexes to issue-linked plans.
The architecture gates and approval rules are unchanged. Earlier amendment reports follow.
Sipke Schoorstra ratified ADR 0108 on 30 December 2026 on his authority alone, open to dissent from Joey Barten and Frans van Ek.

SYNC IMPACT REPORT — 9.0.0 -> 10.0.0 (2026-12-30)
MAJOR. Apply ADR 0106 after ADR 0107 and re-pin to framework v8.0.0.
Add §E2.10 for embedded use and protected operations. Amend §E6 R1, R2 and R4 and add §E6.1.
Use PascalCase for static readonly fields under Sipke Schoorstra's 30 December decision on #7679.
The editor configuration and AGENTS.md pin follow the amendment. No template restates the field rule.
No section removed. Existing draft and provisional exclusions, CI tiers and governance are unchanged.
Synchronized with this amendment: contributor conventions, review checklist, plan, spec and task templates.
Approved by Sipke Schoorstra as sole architecture approver on 2026-12-29 (ADR 0106).
Retain existing automated guards until their replacements and regression fixtures are verified.

SYNC IMPACT REPORT — 8.0.0 -> 9.0.0 (2026-12-30)
MAJOR: §E2.8 compares the contract of an activity version, and stores the presentation of the newest build in place (ADR 0107). No Speckit template restates this rule.
Approval: Sipke Schoorstra, 2026-12-30 (ADR 0107).

SYNC IMPACT REPORT — 7.0.1 -> 8.0.0 (2026-12-28)
MAJOR: §E2.8, §E2.9.2 and §E2.9.7 now state what the code does (ADR 0104): picker provenance fields, the built-in intrinsics exception, the input-presentation rewrite, derived validation errors, and one draft mutation command without per-change events. No Speckit template restates these rules.
Approval: Sipke Schoorstra, 2026-12-28, on Sipke Schoorstra's authority alone (ADR 0104).

SYNC IMPACT REPORT — 7.0.0 -> 7.0.1 (2026-12-25)
PATCH: the pinned root-level domains no longer list `Elsa.Caching`, whose packages were removed (#7351). No rule changed.

SYNC IMPACT REPORT — 6.5.1 -> 7.0.0 (2026-12-24)
MAJOR: re-pins framework v7.0.0 (ADR 0103: vertical slices inside modules, §2.1, §2.2 and §2.20 redefined). No Elsa specialization restates those sections, and no Elsa rule changed. Reports before 7.0.0 are removed; git keeps them.
Approval: Sipke Schoorstra, 2026-12-24 (ADR 0103).
-->
# Elsa Workflow Engine Constitution


**Version:** 11.0.0 | **Ratified:** 2026-08-08 | **Last Amended:** 2026-12-30 | **Derives from:** [framework constitution](constitution-framework.md) **v9.0.0**

**Status:** Ratified 2026-08-08 by Sipke Schoorstra. Governance calls for consensus among Joey Barten, Sipke Schoorstra and Frans van Ek; this ratification was taken on Sipke Schoorstra's authority alone and is open to revision if the other architects dissent. Sections marked draft or provisional (§E2.8 activity versioning and Model X, §E2.9) are **not** covered by it.

**Read both files.** This is the Elsa specialization; every framework rule applies by reference with `<App>` = `Elsa`, and a Constitution Check that loads only this file is incomplete (Governance).

## Gate index

The framework Gate index applies. Elsa-specific gates with an automated check (tests in `tests/Architecture/Tests/`, or the generator check named); every other gate is on [docs/contributing/review-checklist.md](../../docs/contributing/review-checklist.md).

| § | Gate | Check |
|---|---|---|
| §E2.2 | Runtime takes no Design reference | `ArchitectureGuardTests.Runtime_projects_do_not_add_design_references`, `.Activity_construction_runtime_path_has_no_design_reference`, `.Dispatch_workflow_modules_preserve_runtime_design_and_transport_boundaries` |
| §E2.3 | `Elsa.Primitives` has no external package | `ArchitectureGuardTests.Elsa_primitives_has_no_external_package_references` |
| §E2.7 | Elsa 3 stays behind the import boundary | `Elsa3MigrationBoundaryTests`, `ArchitectureGuardTests.Runtime_projects_do_not_reference_elsa3_compatibility_projects` |
| §E5 | No project hand-maintains its package version; own-package ranges are bounded at the next major | `NoLiteralProjectVersionGuardTests`, `PackageRangesBuildCheckTests` |
| §E7 | Every test project is in one CI tier; Testcontainers, or a child host in a project of 2 minutes or more, is integration tier | `Elsa.Maps.Generator test-tiers-check` (in "Generated maps") |

## Derivation

`<App>` = `Elsa`. The host today is `Elsa.Workbench`, a development and demo host; the product host is not yet built (§E5). The foundation repo is `github.com/elsa-workflows/elsa-foundation` (created 2026-05-08). A specialization is written `framework §X — Elsa specialization: …`. Terms: [docs/glossary/root.md](../../docs/glossary/root.md) and [docs/glossary/elsa.md](../../docs/glossary/elsa.md).

## §E2 Elsa domain decomposition

### §E2.1 The Elsa domain tree

The pinned root-level domains (D1): `Elsa.Activities`, `Elsa.Agent`, `Elsa.AI`, `Elsa.Api`, `Elsa.Attention`, `Elsa.Decisions`, `Elsa.Diagnostics`, `Elsa.Etl`, `Elsa.Events`, `Elsa.Expressions`, `Elsa.Foundation`, `Elsa.Git`, `Elsa.Http`, `Elsa.Locking`, `Elsa.Mediator`, `Elsa.Modularity`, `Elsa.Persistence`, `Elsa.Pipelines`, `Elsa.Primitives`, `Elsa.Rules`, `Elsa.Secrets`, `Elsa.Serialization`, `Elsa.Studio`, `Elsa.Tasks`, `Elsa.Workflows.Dashboard`, `Elsa.Workflows.Design`, `Elsa.Workflows.Publishing`, `Elsa.Workflows.Runtime`, `Elsa3`. Purposes: [docs/reference/elsa-domain-tree.md](../../docs/reference/elsa-domain-tree.md); packages: the generated [domain map](https://github.com/elsa-workflows/elsa-foundation/blob/generated-maps/docs/maps/domain-map.md) (published on the `generated-maps` branch). `Elsa.Workbench`, `Elsa.Architecture`, `Elsa.Samples` and `Elsa.Testing` are host and test groupings, not domains.

### §E2.2 Workflows.Design ↔ Workflows.Runtime bounded-context split

**framework §2.18 — Elsa specialization.** `Elsa.Workflows.*` splits into two co-equal sub-domains with separate persistence: `.Design.*` designs and persists workflow definitions; `.Runtime.*` executes workflows and persists runtime state. Their packages (§E2.2.1 Design, §E2.2.2 Runtime): [elsa-worked-examples](../../docs/reference/elsa-worked-examples.md#design-and-runtime-packages).

**Hard rule.** No `Elsa.Workflows.Runtime.*` project depends on `Elsa.Workflows.Design.*`. An exception needs a guard allow-list entry plus program-goal tracking. The Design → Runtime seam itself is deferred (framework Deferred).

**§E2.2.3 Deployment-shape gate.** The split exists so Elsa supports Design-only, Runtime-only and combined deployments. A change to it MUST preserve those shapes or amend this section.

### §E2.3 `Elsa.Primitives` charter

**framework §2.3 — Elsa specialization.** `Elsa.Primitives` is the framework's `<App>.Primitives`; it replaced the historical `Elsa.Common` leakage surface. Elsa delta: it also holds base entity abstractions, and `Elsa.Foundation.Core` is held back until a coherent set of foundation contracts needs it ([decomposition](../../docs/reference/elsa-worked-examples.md#elsaprimitives-decomposition)).

### §E2.5 `ElsaDbContextBase` — opt-in capability, not requirement

**framework §2.9 — Elsa specialization.** Elsa offers an **opt-in** `ElsaDbContextBase` whose save/load hooks (`IEntitySavingHandler`, `IEntityLoadingHandler`) run before `SaveChangesAsync` reaches EF Core and, on provider read paths, after materialisation; their §2.6.1 event mirrors are `EntitySaving` and `EntityLoading`. It is shared EF Core infrastructure and one way to enforce persistence invariants, never the only one.

**Hard rules:** consumer-owned `DbContext` types stay first-class; the EF contract-layer constraint is `where TDbContext : DbContext`, never `ElsaDbContextBase` or `IElsaDbContext`; consumers install Elsa's mappings and contracts without inheriting the base. The hooks are documented as opt-in in their module's README.

### §E2.6 Runtime contract — executable-always-runs and artifact-only design

**§E2.6.1 Executable-always-runs.** A published runnable artifact MUST load and execute. No condition internal to the runtime (missing activity types or modules, registry drift, runtime-infrastructure misconfiguration) may break that; such a failure is a bug. Whether an artifact may run for a tenant, environment, role or business state is a domain gate in domain code: it may deny execution, never destroy executability.

**§E2.6.2 Artifact-only runtime.** The runtime depends only on the runnable artifact (`WorkflowExecutable`, §E2.9) and the runtime features that interpret it. Source definitions, history, drafts, layout and visualisation stay on the Design side, reachable by foreign key but never needed to execute; a runtime that loads design-side data to execute violates §E2.2 ([detail](../../docs/reference/elsa-worked-examples.md#runtime-contract)).

### §E2.7 Elsa 3 backward compatibility — import-only

Elsa 3 compatibility is **one-way, one-time import**: adapter modules named `Elsa3.<Domain>.Import` (today `Elsa3.Activities.Design.Import`) map Elsa 3 definitions, descriptors and schemas to Elsa 4 entities, which then run natively. Shared support (`Elsa3.Models`, `Elsa3.Mapping`) is not an adapter and takes no suffix. Out of scope: dual-run in one process, Elsa-3-shaped view models for elsa-studio, round-trip translation back to Elsa 3.

### §E2.8 Activity catalog is the single source of truth for picker visibility

Every activity the design-time picker can show is a persisted `ActivityDefinition` row whose versions carry provenance (`SourceKind`, `SourceId`, `CreatedAt`), except the engine's built-in intrinsics. The picker MUST query the catalog store and, apart from the intrinsics, never live providers or loaded assemblies; every source (CLR module, workflow, JSON file, script) reaches it through the catalog, and there is no `IsBrowsable` toggle. Intrinsics are code-owned, supplied by an `IBuiltInAuthoringDescriptorProvider`, always addable, outside the availability policy and not versioned by SemVer; nothing else may use that provider. The host's activity registry may hide or mark a row it cannot run and add runtime facts to it. Context-aware filtering (tenant, role, feature flags, licensing) narrows the catalog's output and never creates entries ([detail](../../docs/reference/elsa-worked-examples.md#activity-catalog)).

**Activity versioning** *(draft pending ratification)*: an author-owned SemVer 2.0.0 string from the declaring assembly, overridable by `[Version("…")]`; never an engine-assigned integer.

**Reconciliation — Model X** *(provisional pending architecture review)*: catalogs reconcile from trusted sources at creation time only, with no operational sibling, `LastSeenAt`, `IsStale` or `RemovedAt`. Lookup is by `(DefinitionId, Version)`, ignoring build metadata: absent → create, unless the definition is edited in Studio on this host or its publication is refused; present with another `Hash`, which covers the contract → throw `ActivityVersionHashMismatchException`; same hash with another presentation (labels, help texts, editors, options, order, tier, icon, palette hints) → store that presentation in place, unless it comes from an older build than the stored one; otherwise → skip or throw per source configuration. Nothing else of a stored version changes. Versions are never deleted and sort by SemVer.

### §E2.9 `WorkflowDefinitionState` scope policy + architectural triplet

**Status:** provisional pending architecture-review ratification; it revises in tandem with §E2.8. History: [elsa-worked-examples](../../docs/reference/elsa-worked-examples.md#workflow-definition-state).

`WorkflowDefinitionState` is the canonical authored document of a workflow definition, stored on `WorkflowDefinitionVersion` (immutable) and `WorkflowDefinitionDraft` (mutable).

- **§E2.9.1 In scope:** variables; one authored `RootActivity` of any kind, whose composition belongs to that activity's own contract; workflow-level `Inputs`/`Outputs`; `WorkflowActivityOptions` and `StrategyOptions`. `ActivityNode` MUST NOT expose a generic child collection, connection list, start-child member or executable mirror, and core MUST NOT define framework-wide slot names, metadata keys or edge records for activity-specific concepts.
- **§E2.9.2 Out of scope:** runtime state (§E2.2, §E2.6); executable and build metadata; publication and deployment state; listing and search projections; security and ownership; designer layout (the `…Layout` siblings); validation errors (derived from the state, never persisted). An ambiguous new member is escalated and settled by amending this section.
- **§E2.9.3 Triplet:** State (authoring), read models and projections (reading) and `WorkflowExecutable` (executing, compiled from an immutable version) MUST NOT be merged.
- **§E2.9.4 Enforcement:** the XML doc header on `WorkflowDefinitionState` and review; a scope analyser waits for a future code-analysers epic.
- **§E2.9.5** Workflow-definition reconciliation follows Model X (§E2.8); no workflow-design entity carries per-pass mutating fields.
- **§E2.9.7 Draft mutation:** one `IUpdateDraftCommand` takes the complete desired state with its layout beside it, and inside the per-draft lock assigns it, validates it and persists atomically. The last writer wins unless the request names the revision it read, which must then still be current. It publishes `DraftValidated`; it computes no per-change events. Lifecycle commands (`ICreateDraftCommand`, `ICloneDraftFromVersionCommand`, `IDiscardDraftCommand`, `IPromoteDraftToVersionCommand`) stay separate; a clone is a `DraftCreated` carrying `SourceVersionId`. Adding or submitting a definition and applying an activity upgrade write drafts themselves and publish no draft lifecycle event. Read-only commands use the named read ports. `DraftValidating` (Sequential) is published wherever a draft is validated; `DraftValidated` (Background) follows a create, clone or update. Validation needs the host's inline event publisher and `DraftValidated` its deferred publisher.

### §E2.10 Embedded operations and optional HTTP

**framework §§2.1, 2.5 and 2.6.7 — Elsa specialization.** Keep CShells out of Core. Use CShells for feature composition and share the plain DI registrations. An optional integration may depend on `CShells.Abstractions`. Keep the HTTP adapter independently activatable. Preserve [endpoint ownership, binding and security metadata](../../docs/adr/0068-first-party-rest-apis-use-aspnet-core-minimal-apis.md).

For protected application services, declare a partial consumer interface beside the implementation contract. Generate the decorator and diagnostics. Require an explicit authorization declaration on every operation. Register replacements behind the decorator. Resource-dependent policies stay in ordinary C#. Expose no second public route to the unprotected implementation.

- An ordinary method call checks authorization and distinguishes unauthenticated callers from denied callers through shared exceptions. Translate them centrally at the HTTP boundary.
- Generate an advisory `Can` member by default. An ordinary call still authorizes after a successful preflight.
- Generate `Try` only by opt-in. Authorize once and invoke at most once. Return only the authorization outcome and the ordinary value on success. Preserve cancellation and domain and infrastructure failures.
- Verify denial before mutation through both embedded and HTTP entry points. Other modules consume the protected interface unless a distinct integration boundary is justified.

## §E5 Elsa packaging and versioning

**framework §2.13 — Elsa specialization.** `hosts/src/Elsa.Workbench.Host` is a development and demo host, not the product; it publishes as `elsaworkflows/elsa-workbench`. A clean product host is a product specification, and the `Elsa.Server` name and `elsaworkflows/elsa-server` image are reserved for it.

**One version line until GA** ([ADR 0080 D4](../../docs/adr/0080-elsa-4-simplification-decisions.md#d4--pre-ga-cleanup)): every package shares one version line until 4.0 GA; post-GA versioning is revisited once #2576 retires Line A. **Versions are computed, not authored:** no project hand-maintains `<Version>`, `VersionPrefix`, `VersionSuffix` or `PackageVersion`; `PackageVersioning.props` derives each package's version. **Dependency ranges on this repository's own packages carry an upper bound at the next major**. **Version magnitude** is to be enforced mechanically against the last released baseline: a bump smaller than the detected API delta fails (not yet built; ApiCompat is a separate issue). **Nuplane:** Strategy B per framework §3; a domain's `.Core` is not host-pinned, because a clean host carries no domains, and Nuplane promotes it to a shared assembly within that domain's subtree when the domain is installed, first- and third-party alike. Strategy A is not the default but not excluded. Small-project audit and reversibility notes: [elsa-worked-examples](../../docs/reference/elsa-worked-examples.md#elsa-packaging).

## §E6 Type-naming rules

**framework §2.2 — Elsa specialization.** R1–R8 govern Elsa-owned types (D8). Review new and renamed types. External mirrors are exempt. Preserve persisted and wire identities during naming changes, including type discriminators, document kinds, checkpoint constants, `nameof()`-derived names, stored JSON member names, enum values, type aliases, activity identifiers and executable hashes. Make the stable value explicit and explain any divergence. A deliberate change follows the [data transition rules](../../docs/adr/0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md#how-it-is-applied). See [naming examples](../../docs/reference/elsa-naming.md).

- **R1** Use the shortest unambiguous name that describes the operation and role. A reader must be able to identify it outside the namespace. Avoid standalone `Endpoint`, `Request`, `Response`, `Handler` and `Validator`.
- **R2** Include domain words when they clarify the action. Prefer `RotateSecretEndpoint` to `Endpoint`. Avoid repeating namespace words that add no meaning.
- **R3** Banned vague words: `Manager`, `Helper`, `Util(s)`, `Info`, `Data`, `Object`, `Service` (when a specific role fits), `Processor`. External mirrors (`UserManager`, `IApplicationManager`, `IRoleManager`, `ILiquidTemplateManager`) keep their names.
- **R4** One suffix, one meaning: `…Source` returns on request (reserved for that sense, *pending maintainer consensus*); `…Contributor` pushes into a context (→ `…Extension`, ADR 0080 D5); `…PreProcessor`/`…PostProcessor` phased; `…Validator` returns findings; `…Store` persists a cohesive set of records or values (replace `…Repository`); `…View` wire projection, `…Response` its envelope, which may share a file; `…State` data structure, `…Status` lifecycle enum, which may share a file when a type has both; `…Provider` yields, `…Factory` constructs, `…Resolver` maps key→value, `…Registry` holds registrations; `…Executor`/`…Runner` do the work, `…Router`/`…Dispatcher` select and forward, `…Orchestrator`/`…Coordinator` sequence; `…Handler` only for mediator and sanctioned entity-lifecycle handlers.
- **R5** Concrete domain nouns over borrowed infra metaphors; kept jargon (`Quiesce`, `Passivation`, `ControlPlane`, `Nuplane`) MUST have a `docs/glossary/elsa.md` entry.
- **R6** One concept, one head noun; the head makes the distinction.
- **R7** Default-implementation prefixes `Default…`, `InMemory…`, `Noop…` and the provider prefix `Ef…`.
- **R8** `Agent` is reserved for user-defined agents (the `Elsa.Agent` domain) and `Assistant` for the assistant in Studio (the `Elsa.AI` domain); workflow-execution roles use `Actor`/`Worker`/`Host`.

**Exceptions:** provenance `Source…` names, OpenTelemetry `ActivitySource` mirrors and the existing origin-value `…Source` types; the serialized single-payload `…Response` types in `Elsa.AI.Api` and `Elsa.Foundation.Identity.Api`; older `…State` enums with serialized values; the scheduler `…WorkHandler` family. New and renamed types conform or record an explicit exception. **Protected names (NM-14):** `Bookmark`, `Trigger`, `Incident`, `Outbox`, `Checkpoint`, `WorkItem`, `Hold`, `PauseGate`, `Envelope` and `Slot` are exempt from shortening pressure.

### §E6.1 Readable implementation and test names

Use PascalCase for constants and `static readonly` fields. Use `_camelCase` for all other private fields. Spell out `cancellationToken`, `context`, `request` and `exception`. Use primary constructor parameters directly unless a field adds a guarantee. Name the file after the main type. Small related types may share it.

Use behavioral test statements with underscores, such as `A_stale_revision_cannot_overwrite_a_newer_secret`. Apply the [backend conventions](../../docs/contributing/backend-conventions.md) to the changed capability and its tests. Keep serialization and operation identifiers independent of source renames.

## §E7 CI test tiers

Every test project is in `tools/ci/test-tiers.json` in exactly one tier (spec 263). A project that reaches Testcontainers, directly or through a referenced test project, or that launches a child host and takes 2 minutes or more, is **integration** tier; every other project is **PR** tier. A project is wholly one tier: per-test traits never assign one. The two tiers, the draft rule and the quarantine list: [docs/contributing/merging.md](../../docs/contributing/merging.md#ci-tiers).

## Governance

**Amendment process** (D7): the framework's ADR process. A numbered decision under `docs/adr/` is ratified by consensus of Joey Barten, Sipke Schoorstra and Frans van Ek, folded in with a version bump, and propagated to affected contributor guidance and checks in the same change. This file re-pins the framework version on every framework bump and versions itself the same way: PATCH for wording, MINOR for new or expanded Elsa guidance, MAJOR for a removed or redefined Elsa rule.

**Constitution Check loads both files.** Before research and again after design, check the requirements and plan linked from or recorded in the issue. Load this file and [the framework](constitution-framework.md). Apply both Gate indexes and [docs/contributing/review-checklist.md](../../docs/contributing/review-checklist.md). CI enforces what admits mechanical checking, notably the §E2.2 asymmetry. A rule that cannot be applied cleanly is escalated to the architects.
