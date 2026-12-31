# Constitution review checklist

The constitution gates that no test or analyzer checks. A reviewer, or a plan's Constitution Check, walks the lines that the change touches. The gates with an automated check are in each constitution's Gate index: [framework](../../.specify/memory/constitution-framework.md#gate-index) and [Elsa](../../.specify/memory/constitution.md#gate-index). Each line names its section; the constitution text governs where the two differ.

These questions can help when reviewing a diff.

- Could existing code do the same job more simply?
- Do the names use the domain's own terms? Can you follow the decision and its consequences in the code nearby?
- What distinct failure would each test catch? If a test was removed, was the behaviour deliberately retired, or can you name a remaining test that exercises the same path with the same inputs and checks the same outcomes?

- For execution changes, check the [kernel async rules](backend-conventions.md#keep-asynchronous-behavior-predictable), simulation and cost evidence. Inspect mixed projects before enabling any weaving.
- For moves and renames, compare stored names, values, aliases, activity keys and executable hashes under [ADR 0103](../adr/0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md#how-it-is-applied). Verify recipe feature identities as well as schema checks.

## Framework

- **§2.1** Trace one operation from an embedded call to its domain logic and from the optional endpoint to the same logic. Check Core's direct and transitive dependencies, including the installed package. Keep HTTP, EF Core, CShells and helpers out. Only an intrinsic dependency justifies another Core reference.
- **§2.2** Namespaces follow folders. Technical groups stay inside one substantial capability. Use a provider suffix only where needed. A contributor-only feature follows `<App>.<ModelDomain>.<ConsumerDomain>`. A separate contracts assembly has a demonstrated independent consumer or dependency boundary.
- **§2.3** A type with a recognisable domain is not in `<App>.Primitives`; no eager `<App>.Foundation.Core`.
- **§2.4** A helper belongs to one domain, has no `IFeature`, and no `.Core` references it.
- **§2.5** Shell composition uses the same explicit registrations as ordinary DI. Feature classes retain virtual `ConfigureServices`. Every service interface or additional customization hook has a specific consumer, replacement, testing or authorization purpose.
- **§2.5.1** Use scoped services by default. Check each singleton for documented need, safe concurrency, ownership and isolation. Never capture scoped state.
- **§2.6** Required work uses the owning capability's supported contract. Any mediator has a concrete purpose and explicit failure semantics.
- **§2.6.1** Sequential is unshielded; a reading-back publisher uses Sequential; handlers are independent; a fan-in uses a contributor interface and one aggregating handler; the suffix matches the shape; contribution points are named events.
- **§2.6.2** An explicit selection wins over its default in either order. Two competing selections fail in either order. Contributions still compose. Shell overrides respect host policy.
- **§2.6.3** No dependency hidden behind anonymous dispatch; nothing is read back from a Background publish.
- **§2.6.4** A surface with design-time and runtime consumers is two contracts.
- **§2.6.5** A sync contributor meets all three criteria; reviewers challenge it.
- **§2.6.6** The strategy and failure policy are deliberate; event names carry no `On` prefix; gate/outcome pairs are `Xxxing`/`Xxxed`.
- **§2.6.7** Each protected operation declares its policy or anonymous access. Exercise missing and contradictory declarations. Confirm embedded, HTTP and replacement paths cannot bypass denial. Keep pure calculations independent of caller identity.
- **§2.7, §2.7.1** Isolate external dependencies behind adapters. Use the coupling pattern appropriate to the dependency.
- **§2.8** Extension methods are easy to find and leave business decisions with the owner.
- **§2.9, §2.9.1** Store contracts preserve invariants without requiring a base context or generic CRUD surface. Provider entities and provider-only state stay private. Test lossy conversions and storage-specific risks.
- **§2.10** Persistence commands and queries are separate methods.
- **§2.11** DI diagnostics surface missing and duplicate registrations.
- **§2.13** Packaging cohesion follows dependency cohesion.
- **§2.14** An integration and its consumption-shapes are separate modules; a two-system unit is its own module.
- **§2.16, §2.16.1** Each new assembly earns its dependency, packaging, activation or isolation boundary. Check every affected package and caller.
- **§2.17** Shared knowledge has a clear owner. Avoid coupling unrelated code merely because it looks alike.
- **§2.18.1–§2.18.3** Describe the domain in one sentence. Check that callers share the same semantics before consolidating a policy. Keep private collaborators private.
- **§2.19** Feature names are stable and unique; a rename is a new feature plus retirement.
- **§2.20** Keep concrete providers at the edge. Verify specific package references and a real second use before adding a provider family.
- **§2.21.1** Identify the surviving regression proof or retired behavior for each removal. Compare inputs, provider, failure path and assertions. Preserve required provider checks, release coverage and isolation.
- **§2.22, §2.22.1, §2.22.2** Feature docs list handlers, contributors and tasks; `EXTENSION_POINTS.md` changes in the same unit; the root index links every catalog.
- **§2.23.1, §2.23.2** Exercise wiring that carries logic, plain DI without a shell or web host, replacement and cancellation. Prove behavior at the cheapest level that exposes the risk. Avoid source-text assertions.
- **§2.23.3** A type is public for what it means to someone building on the application, not because another project uses it or because nothing does. An `[InternalsVisibleTo]` grant to another production project (same domain only, which the guard checks) passes the sibling test: a third party writing the same kind of package would not need the type; if it would, the type is a public extension point instead.
- **§2.23.4** Exposed hidden coupling is lifted to a contract, not reproduced in a stub.
- **§2.23.5** Infrastructure exceptions are wrapped in domain exceptions at the boundary.
- **§2.24 (draft)** The change uses a catalogued pattern or raises a new one.
- **§2.25.2, §2.25.3** Only a consolidation review retires artifacts (terminal spec status, superseded guard tests, stale catalog entries, generators without consumers); a removal is backed by build or test evidence, not a census.
- **§4.1, §4.2** The version bump matches the SemVer class of the package's surface change: a removed or renamed member or event, changed signature, required interface member or feature rename is a major.

## Elsa

- **§E2.2.3** Design-only, Runtime-only and combined deployments still work.
- **§E2.5** `ElsaDbContextBase` stays opt-in; no contract requires it.
- **§E2.6** A published artifact always runs; the runtime needs no design-side data.
- **§E2.8** The picker reads only the activity catalog, apart from the engine's built-in intrinsics.
- **§E2.10** The protected consumer is an explicit partial interface. Check generated diagnostics and denial before mutation. Verify `Can` is advisory and opt-in `Try` authorizes once and preserves non-authorization failures.
- **§E2.9 (provisional)** `WorkflowDefinitionState` gains no out-of-scope member; `ActivityNode` gets no generic child collection, connection list, start-child member or executable mirror (§E2.9.1); State, read models and `WorkflowExecutable` stay separate (§E2.9.3); draft mutation stays one full-state command; workflow-definition reconciliation follows Model X and no workflow-design entity gains per-pass mutating fields (§E2.9.5).
- **§E5** One version line until GA; `Elsa.Server` stays reserved; Nuplane promotes a domain's `.Core` within its subtree, never host-pinned. Until the magnitude gate is built, a change to a package's public API is compared by hand with the last released baseline, and the bump must cover the delta (§4.2). Every packed library declares its public members in its [central API baselines](../../tools/versioning/README.md#public-api-baselines). CI refuses a change that `PublicAPI.Unshipped.txt` does not record (RS0016/RS0017, warnings in a local build; `python3 tools/versioning/public_api.py <project>` writes it), so that diff is the review of the shape change. An additive overload on a class or static type is Minor; a new required interface member, including an interface overload without a default implementation, is Major (§4.2); replacing a signature, including adding an optional parameter to an existing method, is binary-breaking and keeps the old overload until the ports are locked.
- **§E6, §E6.1** Review names in search results, stable operation IDs and behavioral test names. [Reproduce the backend checks](backend-conventions.md#verify-a-backend-change) on the revisions under review and follow changed contracts to their callers.
- **§E7** A new test project has an entry in `tools/ci/test-tiers.json`, in the integration tier if it reaches Testcontainers or launches a child host and takes 2 minutes or more; a quarantine entry names its open tracking issue (`test-tiers-check`; [CI tiers](merging.md#ci-tiers)).
