# Root/Framework Glossary

These are framework-level terms. Elsa-specific bindings live in [elsa.md](elsa.md).

| Term | Canonical meaning |
|---|---|
| Host | The application process that composes and runs selected modules/features. |
| Baseline | The shared default contract from which an owner's configuration derives; for JSON, the read-only `JsonBaseline` in the [serialization rule](../serialization.md#json-rules). |
| Module | A package/project boundary that ships code. A module may contain one feature or several closely related features. |
| Feature | A coherent capability with a named activation/configuration surface. Feature identity is used for navigation, composition, and dependency reasoning. |
| Feature identity | The stable logical identity of a feature, used by hosts, configuration, diagnostics, telemetry, maps, and tooling. It is not display text and not proof of activation dependency. |
| Domain | A cohesive area of responsibility with its own language and ownership boundary. A domain should be describable in one verb-led sentence. |
| Application | A concrete host built from the framework by composing selected domains, features, packages, and configuration. |
| Foundation repo | The repository that carries the application baseline: host setup, primitives, main-domain `.Core` libraries, default foundation implementations, and architecture knowledge. |
| `.Core` | The domain's supported contracts, behavior, ordinary defaults and plain service registrations. Embedded callers can use it without the HTTP adapter, shell or a particular persistence provider. |
| Thin implementation | Dependency-light mechanical code such as delegation, wrapping, simple defaults, guards, option binding, or trivial value transformation. |
| Heavy dependency | A dependency that pulls meaningful transitive, native, infrastructure, provider, or engine weight into a package; heavy dependencies are forbidden in `.Core` libraries. |
| Provider | A concrete implementation for a specific backing technology or runtime environment, usually expressed with a provider suffix. |
| Umbrella module | A provider-agnostic module without a provider suffix. It is justified only when real shared provider-neutral code exists. |
| Bundle | A packaging convenience that references other modules without owning new functionality; not a constitutional architecture concept. |
| Multiple features per module | A permitted packaging shape only when the grouped features share the same dependency envelope; a heavy dependency needed by only some features triggers a split. |
| Contribution | Adding an implementation alongside built-ins. The owning domain aggregates all registered contributions through one owner-owned flow. |
| Replacement | An explicit choice of implementation that supersedes a default. Competing explicit choices are an error. |
| Source | A contribution interface that returns values for an owner-owned aggregation flow. |
| Contributor | A contribution interface that receives a context and acts on it for an owner-owned aggregation flow. |
| Startup task | A startup-time task used for composition, registry population, or other deterministic bootstrapping. |
| Event | The in-process message concept represented by `IEvent`. Behavior depends on the publishing strategy. |
| Event strategy | The delivery behavior for an event, such as Sequential, Parallel, or Background. |
| Event dispatcher failure policy | The publisher-owned policy for handler failures across the dispatch loop, such as throw immediately, run all then throw aggregate, or log and continue. |
| Event subscriber failure classification | The subscriber-owned classification of what its own handler failure means, such as business-critical, optional, telemetry-only, retryable, dead-letter-worthy, or operationally escalated. |
| Extension point | A published surface where another feature or module may replace, contribute, subscribe, inherit, or otherwise extend behavior through an approved contract or cataloged mechanism. |
| Dependency | A declared or actual requirement from one module/feature/project/package to another. Reason about dependencies at the smallest stable boundary. |
| Compatibility | Whether a set of packages/features can coexist, based on public contracts and external/transitive package requirements. |
| Shell | A composed host/application setup that activates selected features. It is not a tenant and not a persistence scope. In CShells, one named shell is one service container; see [CShell in the Elsa glossary](elsa.md). |
| Work unit | A planned architecture or feature change with intent, acceptance criteria, tasks, and verification. |
| Ratification | Formal acceptance of a constitutional decision by the named architecture decision makers. Draft decisions may guide work, but must remain visibly draft. |
| Capability | A cohesive group of related operations within a module, such as secret management. Use the domain word in code. The former `Capability` label for an activatable feature stays retired. |
| Envelope | Retired vocabulary. Use `module`. |
