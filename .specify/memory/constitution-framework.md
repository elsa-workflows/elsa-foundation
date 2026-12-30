<!--
SYNC IMPACT REPORT — 8.0.0 -> 9.0.0 (2026-12-30)
MAJOR: ADR 0108 removes the mandatory template workflow. Propagate amendments to derived constitutions, guidance and checks.
The architecture gates and approval rules are unchanged. Earlier amendment reports follow.
Sipke Schoorstra ratified ADR 0108 on 30 December 2026 on his authority alone, open to dissent from Joey Barten and Frans van Ek.

SYNC IMPACT REPORT — 7.0.0 -> 8.0.0 (2026-12-29)
MAJOR. ADR 0106 changes which code belongs in Core and how modules expose behavior.
§§2.1–2.2, 2.5–2.6 and 2.20 move from type shape to dependency and activation boundaries.
§2.6.7 adds protected calls. §§2.8–2.9 and 2.16–2.18 replace mechanical size and reuse tests
with ownership and provider rules. §§2.21 and 2.23 add evidence for embedded use and distinct risks.
No section removed. No change to the status of §2.24, governance or package versioning.
Synchronized with this amendment: derived constitution, glossary, review checklist, plan, spec and task templates.
Approved by Sipke Schoorstra as sole architecture approver on 2026-12-29 (ADR 0106).
Retain existing automated guards until their replacements and regression fixtures are verified.
-->

# Modular Software Design Framework Constitution

**Version:** 9.0.0 | **Ratified:** 2026-08-08 | **Last Amended:** 2026-12-30

**Status:** Ratified 2026-08-08 by Sipke Schoorstra. Governance calls for consensus among Joey Barten, Sipke Schoorstra and Frans van Ek; this ratification was taken on Sipke Schoorstra's authority alone and is open to revision if the other architects dissent. A section marked draft (§2.24) is **not** covered by it.

**Layer:** the generic gate layer; the Elsa constitution, [constitution.md](constitution.md), derives from it. Terms: [docs/glossary/root.md](../../docs/glossary/root.md). Rationale and examples: [docs/reference/](../../docs/reference/README.md).

## Gate index

The index lists automated checks and two proposed replacements. Keep the existing type-shape and layout checks active until the replacements pass positive and negative fixtures. Review the remaining gates against the [review checklist](../../docs/contributing/review-checklist.md).

| § | Gate | Check |
|---|---|---|
| §2.1 | A `.Core` references no implementation or helper project | `ArchitectureGuardTests.Core_projects_do_not_reference_implementation_projects` |
| §2.1 | A `.Core` takes no heavy package | `ArchitectureGuardTests.Core_projects_do_not_reference_heavy_packages` |
| §2.1 | Check Core dependencies and public entry points. Permit behavior owned by the domain. | Replace the type-shape test in `ArchitectureGuardTests` with dependency and embedding checks before adoption. |
| §2.1, §2.2, §2.6.7 | Verify layout, namespace, cross-module access and the reason for an interface. | Update `tools/ci/module_layout.py` and add semantic checks for protected services. A `partial` declaration alone grants no exemption. |
| §2.2 | No `/core/` or `/modules/` solution folder; project paths follow the domain tree (other naming rules: review) | `ArchitectureGuardTests.Solution_has_no_global_layer_marker_folders`, `.Project_paths_match_domain_tree_convention` |
| §2.3 | `<App>.Primitives` has no external package | `ArchitectureGuardTests.Elsa_primitives_has_no_external_package_references` |
| §2.5, §2.23.1 | Every feature composes and its services resolve (virtual `ConfigureServices` and inheritance shape: review) | `FeatureCompositionTests.Every_feature_composes_and_each_service_it_registers_resolves` |
| §2.9 | Persistence contracts take no concrete provider | `ArchitectureGuardTests.In_scope_persistence_contract_projects_remain_free_of_concrete_provider_dependencies` |
| §2.20 | Only admitted projects resolve EF Core packages | `EfCoreDependencyGuardTests` |
| §2.23.3 | Grants stay in the granting project's own domain: its test assemblies and, from a production project, its production projects; tracked public surface; feature classes public and not sealed | `ArchitectureGuardTests.InternalsVisibleTo_grants_stay_within_the_granting_domain` (reads the grants compiled into every production assembly, so every way of declaring one counts; refuses a grant across domains, from or to a project in no domain, from a test project to production code, or to a name no project has; the Workbench exception is listed; the sibling test for a same-domain production grant is judged at review), the build (a packed library without its `PublicAPI` files does not compile), `FeatureClassShapeGuardTests` (per activated domain; #2591 activates it domain by domain). |

## Preamble — What this document is

This is the constitution of a **Modular Software Design Framework**, with Nuplane and CShells as supporting technologies. Its framework-neutral rules govern how an application decomposes into modules and features, how those depend on each other, how they are packaged and versioned, and how they compose at runtime.

An application writes a derived constitution that cites a version of this document, pins its **root domain name** (`<App>`), adds specializations and links its examples. **Derivation:** every rule here applies by reference; where the derived constitution is silent, this document applies; an override is declared as `framework §X — <App> specialization: …`.

## Glossary (working definitions)

Canonical terms live in [the root glossary](../../docs/glossary/root.md). A capability groups related operations. A feature has an activation identity. A module may expose multiple features when they share dependencies. Split out a heavy dependency needed by only some features. The retired `Capability` and `Envelope` labels for features and modules stay retired.

## §2 The Architecture

### §2.1 Three-Layer Separation — applied per feature

Apply the boundaries within each domain. Create projects for real dependency, consumer or deployment needs. Do not generate a fixed set for every operation.

| Boundary | Typical name | Responsibility | Dependencies |
|---|---|---|---|
| Core | `<App>.<Domain>.Core` | Supported contracts, models, domain and application behavior, ordinary defaults and explicit DI registration | Shared primitives, intrinsic Core contracts, `Microsoft.Extensions.*` abstractions and `Microsoft.Extensions.Primitives`. Exclude implementation and helper projects, HTTP frameworks, EF Core and CShells, including transitive paths. |
| Optional helper or provider | `<App>.<Domain>.<Qualifier>` | Isolate a dependency or implement a provider-specific contract | Depend on Core and the relevant dependency. Keep provider objects private to the adapter. |
| Composition and transport | `<App>.<Domain>` and optional `<App>.<Domain>.Api` | Feature activation, integration and HTTP entry points | Use the same Core registrations available to an embedded caller. A backend must run without its HTTP features or a shell. |

**Inside a module**, group code by capability. Mirror that name in Core, Api and tests. Put transport types with their endpoints. Keep small capabilities flat. Factor out an operation when it helps the reader. Share policies through their owner. Across capabilities call a supported service, never an endpoint or a private implementation. Group shared state transitions and their execution machinery by concern. Organize independent runtime behavior by capability. Review both for cohesion, duplication and clarity. Migrate each module in a verifiable change ([ADR 0103](../../docs/adr/0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md)).

**Cross-`.Core` references** are the primary composition mechanism. **Implementation-to-implementation references** are forbidden between unrelated sub-domains; within one provider family one MAY specialize another (a SQL Server package extending an EF Core base, §2.7.1), directionally and visibly in package names and the dependency graph.

### §2.2 Naming Convention

Use domain names and match namespaces to folders. Avoid package and namespace buckets such as `Features`, `Modules`, `Implementations`, `Providers` or `Adapters`. Prefer `.Core`, a named provider, `.Testing` and optional `.Api`. Extract a separate contracts assembly only for a demonstrated independent consumer or dependency boundary. A technical folder such as `Models` or `Services` may organize a substantial capability. Never group unrelated capabilities under it at project level.

- `<Variation>` is added only when a domain hosts more than one implementation or one implementation implies a variation choice.
- **Secondary-domain sub-rule.** A feature that only contributes implementations of another domain's contributor or provider interfaces, with no models of its own, is `<App>.<ModelDomain>.<ConsumerDomain>`: the domain defining the models wins the prefix. The reverse form is an anti-pattern.
- A class implementing `IFeature` MAY end in `Feature`; its package never has a `Features` segment. The module-composition domain is `<App>.Modularity`, not `<App>.Features`.

### §2.3 The Framework Primitives Library

Small focused packages are preferred: `<App>.Primitives` holds only domainless building blocks (`Result<T>`, `Page<T>`, guard helpers), and a narrower concern gets its own package (e.g. `<App>.Persistence.Primitives`). `<App>.Foundation.Core` is introduced only if foundation contracts (`IFeature`, `IShell`, activation manifest, discovery) emerge as a coherent set that does not fit `<App>.Modularity.Core`, never eagerly.

**Hard rules.** A type with a recognisable domain belongs in that domain's `.Core`. `<App>.Primitives` carries zero external NuGet dependencies, without exception, behind a high admission bar. `<App>.Foundation.Core`, if it exists, carries only what §2.1 allows a `.Core`.

### §2.4 Helper Libraries — domain-owned

A helper library is an optional, non-activatable package of lightweight implementations for one domain, usually isolating a dependency unfit for `.Core`; features of that domain may share it when they share its dependency envelope and lifecycle. It belongs to exactly one domain or sub-domain, is never referenced by a `.Core`, and exposes no `IFeature`. A helper useful across unrelated domains is a smell: its content belongs in `<App>.Primitives` or reveals a missing `.Core`.

### §2.5 Feature Inheritance

Compose features by calling ordinary registrations. Keep shell integration outside Core. If a feature deliberately specializes another feature's registration pipeline, it may inherit the base feature and override `ConfigureServices`. The base feature remains independent of the specialization.

- Keep the framework's feature classes extensible and `ConfigureServices` virtual (§2.23.3). This exception applies to feature composition.
- Default implementations are `internal sealed`. Introduce a contract for public use, a real replacement or testing need, an integration boundary or protected calls (§2.6.7). A single implementation may satisfy any of those needs. Avoid speculative hooks. Register ordinary services explicitly and confine discovery of conventional components to the intended assemblies.

**§2.5.1 Service lifetimes — scoped by default.** Choose a singleton only for a documented need with safe concurrency, ownership and isolation across scopes. Never capture scoped state in a singleton. Check existing lifetimes when migrating a capability.

### §2.6 Cross-feature composition mechanisms

Use a direct call through the owning module's supported contract when a result or specific behavior is required. Put optional integrations at the edge. Never rely on another implementation's internals, data store or incidental side effects. An additional mediator requires a documented benefit and explicit ordering, delivery and failure behavior.

**§2.6.1 Events — the in-process pub/sub + contribution mechanism.** Declare event-based extensions as named `IEvent` types in the owning Core. Features register `IEventHandler<T>` and `IEventPublisher.Publish` dispatches through the shared pipeline. Domain code does not hand-roll handler loops. See [event contribution](../../docs/reference/framework-examples.md#event-contribution).

- **Default Sequential CAN break the caller:** handlers run in DI order, awaited end-to-end, with no exception shielding. Isolation is opt-in through Background (§2.6.6).
- **The publisher owns delivery and failure policy; the subscriber owns failure meaning.** An informational publisher SHOULD publish Background; one that reads contributions back MUST publish Sequential. A subscriber MUST NOT strengthen the publisher's delivery contract; one that must be able to fail the publisher needs a Sequential gate event.
- Handlers MUST NOT depend on each other's ordering or side effects.
- **Fan-in** MUST use a contributor interface plus exactly one action-named aggregating `IEventHandler<PhaseEvent>` that injects `IEnumerable<TContributor>` and writes the event's directly-accessible `ICollection<T>` or rich context. Features register contributors via DI, not handlers. The payload is a `sealed class` with a get-only collection initialised to `[]`. Independent subscriptions (audit, cache invalidation) are unrestricted.
- **Suffix matches shape:** `I<X>Source` returns items (preferred over `Provider`); `I<X>Contributor` receives a context and acts (new ones use `I<X>Extension`, ADR 0080 D5; both accepted until each domain's rename lands); `I<X>PreProcessor`/`I<X>PostProcessor` act at an `Xxxing`/`Xxxed` pair; `I<X>Validator`/`I<X>Handler` are action-named contributors. A return-style interface is never a `Contributor`, nor a context-acting one a `Source`.
- **Registry + StartUp Task** serves sync readers: a startup task publishes `<RegistryName>Initializing` Sequentially and flushes the items into a registry.
- A domain MUST surface its contribution points as named events in its `.Core`. Its catalog (§2.22.1) tags each known contributor intra- or cross-domain, and a contributing feature lists the contracts it satisfies in a **Cross-domain contributions** README section.

**§2.6.2 Replacement contracts — single-implementation services.** Declare a replacement contract's purpose in its API or metadata. Offer at most one explicit selection per application or runtime context. A default yields to that selection. Reject competing explicit selections at registration or startup in either order, including across plain DI and shell composition. Keep additive contributions separate. Where a builder is useful, use `Use…` for a selection, `Add…` for contributions and `Configure…` for options. Validate options before use. Shell settings may override application defaults only within host policy.

**§2.6.3 Explicit dispatch.** A mediator must not conceal a required dependency. Use a named `IEvent` for event contributions. A publisher that needs handler output uses Sequential and reads the contribution payload after the chain. Never read a result back from Background delivery.

**§2.6.4 Design-time vs runtime contract split.** A surface with both a design-time consumer (intellisense, schema validation, declarations, pickers) and a runtime consumer (binding, execution, evaluation) MUST split into two independently dispatched contracts. They MAY share a `.Core` shape record. Neither carries the other's concerns.

**§2.6.5 Sync contributor pattern — rare exception.** A sync contributor interface (`IEnumerable<TContributor>`, invoked synchronously) is permitted only when **all** hold: (1) the dispatch site is intrinsically sync (e.g. `DbContext.OnModelCreating`); (2) contributors add behaviour against a shared target, not data; (3) Registry + StartUp Task cannot apply because the contribution depends on the lifecycle moment. Try §2.6.1 and Registry + StartUp Task first. Every contributor is invoked, none is swallowed, and a rename is MAJOR. Reviewers MUST challenge every use. Example: [elsa-worked-examples](../../docs/reference/elsa-worked-examples.md#sync-contributor-pattern-ientitymodelcreatinghandler).

**§2.6.6 Delivery and failure strategies — one event concept, three responsibility axes.** Delivery strategy and dispatcher failure policy are publisher-owned; a subscriber's failure classification cannot override them. **Sequential** (default): DI order, awaited, the publisher reads contributions back; for gates and contributions. **Parallel**: concurrent, awaited, no read-back. **Background**: queued and drained by `BackgroundEventPublisher`, the publisher returns at once; for audit, telemetry, UI push and signals after a persisted transition. Policies: Throw immediately, Run all then throw aggregate, Log/handle and continue. **Built today:** Sequential throws immediately; Background logs per handler and continues. Run-all-then-aggregate, a per-publish policy selector, classification metadata and Parallel are not built; a publisher needing one raises a work unit instead of hand-rolling it. Diagnostic questions: [architecture-rationale](../../docs/reference/architecture-rationale.md#event-delivery).

**Event naming.** An event type never has an `On` prefix; it names the fact, subject first (`ApiCapabilitiesCollecting`). A gate/outcome pair is `Xxxing` (Sequential) plus `Xxxed` (Background, after persistence): `DraftValidating` / `DraftValidated`.

**§2.6.7 Protected application services.** Enforce caller permissions at the application operation on every supported entry path, including embedded use and replacement implementations. Require an explicit policy or explicit anonymous designation on each operation of a protected contract. Reject missing or conflicting declarations. A caller cannot supply proof of its own authority.

Expose the protected contract to other modules. A distinct integration contract needs a specific purpose and authority boundary. Pure calculations and storage mechanisms need no caller identity. Keep tenancy and storage invariants intact. Do not register an alternative unprotected path to the same action. Ordinary services use trusted operation context independently of transport.

### §2.7 Adapter / Bridge — as a design default

Functionality other consumers could reuse is exposed through an adapter or bridge, so its `.Core` contract carries no external dependency and the third-party package stays in one implementation package ([example](../../docs/reference/framework-examples.md#adapter--bridge)).

**§2.7.1 Decision rule — inheritance, adapter, or provider/contributor.** In order: specializing another implementation's registration pipeline → inheritance (§2.5); isolating a heavy or external dependency → adapter; independent additive contribution → a contributor contract dispatched through events (§2.6.1). Patterns may combine. Always declare the contract's kind (§2.6.2).

### §2.8 Extension Methods — Decision Framework

Keep a focused convenience extension near its owner when it improves discoverability without adding dependencies. Put business decisions in the domain or service that owns them. Judge cohesion and dependency cost rather than method length or caller count.

### §2.9 Persistence Base Context — application-level

The framework mandates no base `DbContext`, no `IEntitySavingHandler`/`IEntityLoadingHandler`, no `I<App>DbContext`. Consumer-owned `DbContext` types stay first-class and MUST be able to install application mappings and contracts without inheriting an application base context; a base context is an opt-in capability of the derived constitution. The only contract-layer constraint is `where TDbContext : DbContext`.

The owning capability defines purpose-specific Store contracts and invariants. Preserve audit, tenant, normalization, atomicity and concurrency semantics on every provider. Keep provider types and query expressions inside the provider. A generic CRUD interface is optional. Map a domain object directly when it fits. When storage requires a different representation, map it to a private provider entity and test the conversion.

**§2.9.1 Domain-level "shadow" properties.** State that participates in a domain invariant must be explicit in the domain model. Provider-only bookkeeping belongs in provider mapping or a provider entity. Keep it out of the public read model unless the caller genuinely needs it.

### §2.10 CQS at the Persistence Boundary

Persistence contracts split commands (mutate; return nothing or a confirmation token such as a new id) from queries (return data, never mutate). A method doing both is a smell.

### §2.11 DependsOn — Fail-Fast and Auto-Resolve modes

`DependsOn` declares static feature dependencies. The host runs in a configurable mode: **Fail-Fast** (a missing required service stops startup) or **Auto-Resolve** (the missing feature is resolved through `DependsOn`). Either way, DI diagnostics MUST surface missing and duplicate registrations ([rationale](../../docs/reference/architecture-rationale.md#dependson-modes)).

### §2.13 Packaging and Versioning — application-level

What ships, how it bundles and how versions are shared are revisable application decisions. The rule: **packaging cohesion follows dependency cohesion**. `.Core` libraries that reference each other update together and their implementations follow; heavy dependencies stay out of every `.Core`; defaults MAY ship beside their `.Core`.

### §2.14 Integration vs. Consumption-Shape — separate modules

An external-system integration and each consumption-shape adapting it (an activity, UI binding, messaging endpoint) are separate modules. A unit integrating two external systems is a boundary smell; if it truly needs both, it is its own module whose name and envelope state both ([examples](../../docs/reference/framework-examples.md#integration-vs-consumption-shape-examples)).

### §2.16 Refactor-cost test

Before moving or splitting a type or project, check dependency direction, package identity and affected consumers. Plan deliberate contract breaks together with their callers.

**§2.16.1 Project boundaries.** Justify a project by independent use, activation, packaging, test isolation or dependency needs. Keep related code together when a split would only add forwarding layers.

### §2.17 Duplication beats dependency

Extract shared knowledge into its natural owner when the callers share meaning and change together. Three occurrences are a useful prompt for review. A few repeated lines can be clearer than a dependency. Avoid catch-all utility projects. Keep the admission rules for primitives (§2.3).

Core may contain domain decisions and ordinary defaults. Dependency direction and responsibility determine admission (§2.1). Keep infrastructure and transport choices in adapters.

### §2.18 Applying the Framework — Methodology for Refactoring a Modular Monolith

Use the [refactoring method](../../docs/reference/refactoring-methodology.md) with §2.21.1. **§2.18.1** Describe a domain's purpose in one verb-led sentence. Separate unrelated responsibilities. **§2.18.2** Publish supported contracts in Core. Keep internal collaborations private. **§2.18.3** Consolidate a shared policy in one owner when the domains need the same semantics.

### §2.19 Feature identity — the feature `name`

A feature's `name` is its stable logical identity: the configuration binding key and the key in diagnostics, telemetry, the features registry, activation manifests and dependency metadata. It is neither display text nor a dependency mechanism (§2.11). Names are unique in the host's package graph and stable across refactors. A rename is MAJOR (§4.2) and not supported in place: create a new feature, then retire the old one.

### §2.20 Provider module decomposition

Keep provider-independent Store contracts with Core. Put provider code in `<App>.<Domain>.<Provider>`. Extract shared provider-family code when a second provider needs it. Reference the specific provider package. Keep concrete provider dependencies in provider-specific features and composition roots. Avoid empty provider or umbrella projects.

### §2.21 Test discipline

**§2.21.1 The golden rule of refactoring.** A refactor preserves behaviour. Tests that still describe valid behaviour MUST keep passing; their setup, fixtures, wiring, dependencies and location MAY change. A refactor MAY rewrite or delete a test whose code was removed or whose behaviour another test proves; the PR names which, and the reviewer checks it; no separate architect approval is needed. A test failing because the refactor changed behaviour it correctly asserted means the refactor is wrong.

Start with one test project per module. Split for different CI tiers, dependencies, environments, isolation or meaningful execution cost. Share expensive fixtures and invariant setup. Keep the facts that distinguish scenarios visible. Prove common behavior on a representative provider and retain real-engine tests where translation, collation, transactions, locks, isolation or recovery differ. Required release and provider checks remain mandatory.

#### §2.21.2 Greenfield test discipline

For greenfield code, TDD, test-after or no automated tests is an application-level choice the derived constitution declares; the framework prescribes no cadence.

### §2.22 Feature documentation

Every feature MUST document the event handlers it registers and the events they handle, the contributor interfaces it implements and the fan-in event each feeds, and the tasks it registers with their cadence. The medium is application-defined.

**§2.22.1 Domain-level extension-points catalog.** A domain whose `.Core` exposes extension points ships `EXTENSION_POINTS.md` at its composition-root feature project (its `.Core` when there is none), with **Overridable contracts**, **Implementable contributor interfaces** (with Known implementations) and **Events**. Each event records at least its name, delivery strategy, one-line meaning, payload, contributor interface (fan-in only) and publication site; other fields are optional (D3). Each overridable contract records its layer badge, default implementation and owning project, signature, when to override and what depends on it. Each contributor interface records its name, kind, layer badge, signature, registration call, the single aggregating handler and Known implementations tagged intra- or cross-domain. Entry spec: [framework-examples](../../docs/reference/framework-examples.md#extension-points-catalog).

**Maintenance obligation (MANDATORY).** The catalog changes in the same unit of work as: (a) a new contract, contributor interface or event; (b) a new contributor implementation anywhere, tagged intra- or cross-domain, with a **Cross-domain contributions** note in the implementer's README; (c) a rename or removal, also MAJOR (§4); (d) a new aggregating handler or changed consumption; (e) a new feature or `.Core` with extension points, which ships its catalog before merge. Drift is caught at review; a test MUST NOT assert on catalog text.

**§2.22.2 Repo-wide extension-points index.** One root `EXTENSION_POINTS.md` links every domain catalog by domain family and holds no inline entries ([example](../../docs/reference/framework-examples.md#extension-points-catalog-example)).

### §2.23 Unit tests

Tests prove behaviour at risk, at the cheapest level that proves it (ADR 0080 D1).

- **§2.23.1 Composition test.** Build a shell containing every feature and resolve its registrations. Test conditional wiring, options, decoration and replacement where they carry logic. For an embeddable module, prove plain DI works without the HTTP adapter or shell and check the installed dependency graph. For protected calls exercise permission and denial before mutation, including after replacement.
- **§2.23.2 Behaviour tests.** Logic-bearing implementations are tested through behaviour, with stubs where cheapest, covering risk: decisions, failure paths, boundaries, concurrency, persistence semantics. Coverage is the reviewer's judgement; trivial branches need no test. Tests MUST NOT assert on markdown, documentation or source text; a mechanically checkable rule gets an analyzer or an architecture test.
- **§2.23.3 Visibility rule.** Feature classes are `public` and not sealed. Implementations are `internal sealed` unless public surface, tested through `[InternalsVisibleTo]` to their own domain's test assemblies. The public surface (contracts users implement or call, models crossing a package boundary, activities, feature classes, options, entry points) is tracked with PublicApiAnalyzers in every packable project. A type is public for what it means to someone building on `<App>` (a host, activity, module or persistence-provider author); that another project of the solution uses it, or that nothing outside its project does, decides nothing. **Sibling test:** when another production project needs an internal type, ask whether a third party writing the same kind of package would need it. If so, it is an extension point and public; if not, the owning project grants `[InternalsVisibleTo]` to that project, only within its own domain. A need from another domain means the type is an extension point or misplaced, and is never granted. A domain is the key the architecture guard reads from a project's path (`ElsaDomains`): the name of a module or of a part of `engine/` or `modules/Workflows/`, so `engine/src/Runtime` and `modules/Workflows/src/Runtime` are one domain. Only the two command-line hosts have one. The #2591 delivery batches are not domains. One exception is kept: the Elsa.Workbench host grants to `Elsa.Modularity.Tests`, for its host-only module-management registry builder. Checked per domain as #2591 realigns each (D6).
- **§2.23.4 Refactoring obligations.** Hidden coupling a refactor exposes is the defect: lift it to a contract, typically a named event, or remove it. A stub MUST NOT reproduce the side effect to pass a test.
- **§2.23.5 Exception boundaries — infrastructure exceptions are wrapped.** Infrastructure exceptions (`JsonException`, `DbUpdateException`, `IOException`, `SqlException`, third-party) MUST NOT escape a feature boundary unwrapped. Rethrow a domain exception from the feature's `.Core` or a sibling, with the original as `InnerException` and identifiers that localise the failure; public methods document it. Wrapping is not swallowing. Reviewers MUST challenge a raw infrastructure exception crossing a boundary ([rationale](../../docs/reference/architecture-rationale.md#exception-boundaries)).

### §2.24 Sanctioned patterns — the closed catalog

**Status:** Draft pending ratification (D4). Code resolves recurring modular-design problems with a catalogued pattern; an ad-hoc pattern is flagged at review. Full table: [framework-examples](../../docs/reference/framework-examples.md#sanctioned-patterns-catalog).

**§2.24.2 The catalog.** Three-layer separation (§2.1); feature inheritance (§2.5); events with Registry + StartUp Task and contributor + single aggregating handler (§2.6.1); delivery strategies (§2.6.6); replacement contracts (§2.6.2); design-time vs runtime split (§2.6.4); sync contributor exception (§2.6.5); adapter / bridge (§2.7); Strategy (selectable algorithm variants, e.g. `IEventPublishingStrategy`); Factory (candidate); provider module decomposition (§2.20); domain-level shadow properties (§2.9.1); CQS (§2.10); integration vs consumption-shape (§2.14); shared read-only serialization baseline with registered deviations ([criteria and worked example](../../docs/reference/framework-examples.md#shared-read-only-serialization-baseline)).

**§2.24.3 Adding a new pattern.** Raise it with the architects; document the use case, criteria for and against, and a worked example; ratify; add it to §2.24.2. A pattern adopted before ratification is debt: ratify or refactor.

### §2.25 Consolidation review — the subtractive obligation

A periodic review (cadence set by the architects; quarterly suggested) is a normal work unit, and the only one with standing to retire artifacts. **§2.25.2 Standing:** move a spec to a terminal status or archive; delete a guard test whose gate was superseded, naming the replacement; prune a stale catalog entry; merge projects under §2.16/§2.16.1; delete generated artifacts and generators without consumers. **§2.25.3 Evidence bar — subtraction is verified, never inferred:** every removal MUST be justified by evidence the build or test suite produces (a compile, a test run, a reachability check, a guard still green without the code); a static census, text search or similarity judgement is not sufficient. **§2.25.4 Report:** what was retired and why, and what was examined and kept.

## §3 Runtime composition — Nuplane Strategy

Nuplane, or software meeting the same intent, loads and replaces modules at runtime. The default is **Strategy B**: the host pins its baseline contract packages and Nuplane loads implementations, helpers and optional features. Strategy A (atomic replacement of a prevalidated runtime) remains a deliberate deployment choice. Replacing a host-pinned `.Core` needs a restart; the application documents its hot-reload boundary.

## §4 Versioning

- **§4.1** The unit of versioning is the module (NuGet package); compatibility is judged at the package boundary, and each version reflects that package's surface and dependency expectations.
- **§4.2** SemVer for `.Core`: **Patch**, no public API or behavioural contract change; **Minor**, compatible expansion (optional types, overloads, extension methods, additive options, default interface members, a new event); **Major**, source, binary or behavioural breakage (removed or renamed members or events, changed signatures, required interface members, changed model semantics, a feature rename).
- Implementation packages follow the same table against their own surface; an absorbed provider upgrade can be a patch.

## Deferred

Not governed until an amendment settles them. Planned work routes through `docs/program-goals/`.

- **§2.12 Configuration & settings classification** (per-host, per-feature, per-tenant, secrets, connection strings), and with it Elsa configuration (formerly Elsa §E4).
- **§2.23.6 Integration testing** (cross-feature composition, real external systems, deployed bundles); §2.23.1–§2.23.2 do not depend on it.
- **Further feature documentation** (§2.22): configuration, registered services, inheritance, feature dependencies.
- **Design ↔ Runtime seam** (Elsa §E2.2): the carrier type, activity-contract surfacing, the role of publication, an `ActivityRegistry`.

## Governance

**Amendment process.** A change is proposed as a numbered decision (in this repository an ADR under `docs/adr/`), ratified by consensus of the architects, folded in with a version bump, and propagated in the same change to derived constitutions and affected contributor guidance and checks.

**Versioning** follows §4.2: PATCH for wording, MINOR for a new or materially expanded section, MAJOR for a removed or redefined rule. Each amendment adds a Sync Impact Report at the top; reports before the current MAJOR are dropped (git keeps them). Derived constitutions re-pin on every bump: review the clarification on PATCH, every specialization on MINOR, everything on MAJOR (usually bumping MAJOR too).

**Compliance and review.** Before research and again after design, check the plan or specification, including one recorded in an issue. Load this file and the derived constitution and apply both Gate indexes and [docs/contributing/review-checklist.md](../../docs/contributing/review-checklist.md). CI enforces what admits mechanical checking. A rule that cannot be applied cleanly is escalated to the architects. Written with `<App>` placeholders, this document can be distributed as-is, versioned independently, or forked.
