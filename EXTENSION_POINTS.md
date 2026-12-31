# Extension Points — repo-wide index

The codebase-wide **index** of the sanctioned ways to extend Elsa without modifying the framework (framework §2.6.1, §2.24.2, §2.22.2). This is the map; the authoritative per-domain detail lives in each domain's own `EXTENSION_POINTS.md`.

## Two axes: override vs. extend

Every seam below is one of two kinds (framework §2.22.1):

| Axis | What you do | Mechanism |
|---|---|---|
| **Override** | *Replace* a default implementation of a `.Core` contract — "bring my own data access / my own commands". | One implementation wins: `services.Replace(...)` / register-your-own. You can override one contract and keep the rest (e.g. swap the commands, keep the built-in queries). |
| **Extend** | *Add* an implementation alongside the built-ins. | A single aggregating handler resolves **all** registered implementations and runs each. Adding one never removes another. |

## Intra-domain vs. cross-domain contributions

When a contributor-interface implementation ships in the **same domain** as the `.Core` contract it satisfies it is an *intra-domain default* — the feature delivers on its Core's promises. When it ships from an **unrelated domain** it is a *cross-domain contribution* — the primary mechanism by which domains extend each other's pipelines without direct coupling (framework §2.6.1).

Each per-domain catalog lists **Known implementations** for every contributor interface, tagged `*(intra-domain — default)*` or `*(cross-domain)*`. Features that implement contracts from other domains note it in their own `README.md` under **Cross-domain contributions**.

## How to read the kinds

Per framework §2.6.1 contributor sub-pattern, an extension interface is one of:

| Kind | Shape | Naming |
|---|---|---|
| **Source** | *Returns* values (pull). `GetX()` / `Read()`. | `I…Source` |
| **Contributor** | *Receives* a context and acts on it (push). `Contribute(ctx)`. | `I…Contributor` |
| **PreProcessor / PostProcessor** | Receives a context and acts at a specific phase. | `I…PreProcessor` / `I…PostProcessor` |
| **Validator** | Action-named contributor: inspects and **returns** findings. | `I…Validator` |
| **entity Handler** | Action-named contributor: receives ctx + entity and **acts** at a persistence lifecycle point. | `I…Handler` |

The action-named suffixes (`…Validator`, `…Handler`) are semantically sanctioned alongside Source / Contributor / PreProcessor / PostProcessor (framework §2.6.1).

**The rule for fan-in contribution flows:** when contributing to a domain's fan-in contribution flow, features implement the typed contributor interface and register it via DI — they do **NOT** register a dedicated `IEventHandler<T>` for that contribution purpose. Exactly one aggregating handler per contribution event resolves `IEnumerable<TContributor>` and dispatches every implementation. Independent subscriptions — auditing, cache invalidation, reacting to an event for a feature's own unrelated purpose — are unrestricted and use `IEventHandler<T>` directly.

## The doc layering

- **per-feature READMEs** — what THIS feature registers/provides; includes a **Cross-domain contributions** section when the feature implements contracts from other domains.
- **per-domain `EXTENSION_POINTS.md`** — the authoritative catalog for THAT domain: its overridable contracts, its implementable contributor interfaces, and (as an **Events** section) the events it publishes.
- **this file** — the repo-wide index that points into each per-domain catalog.

**Root-indexing policy:** this root index includes every discovered `src/**/EXTENSION_POINTS.md`
catalog. Source/contribution-module catalogs are indexed here even when they point back to an
authoritative owner lifecycle catalog. Generated maps report index/catalog drift as review signals,
not automatic constitution violations.

---

## Per-domain catalogs

### Infrastructure

| Domain | Catalog |
|---|---|
| Actors (durable actor types and turn capabilities) | [`foundation/Actors/src/Core/EXTENSION_POINTS.md`](foundation/Actors/src/Core/EXTENSION_POINTS.md) |
| Actors (built-in runtime and partition ownership) | [`foundation/Actors/src/Actors/EXTENSION_POINTS.md`](foundation/Actors/src/Actors/EXTENSION_POINTS.md) |
| Events (substrate — `IEvent`, `IEventHandler<T>`, strategies) | [`foundation/Events/src/Elsa.Events/EXTENSION_POINTS.md`](foundation/Events/src/Elsa.Events/EXTENSION_POINTS.md) |
| Mediator (command / request pipelines) | [`foundation/Mediator/src/Elsa.Mediator/EXTENSION_POINTS.md`](foundation/Mediator/src/Elsa.Mediator/EXTENSION_POINTS.md) |
| Pipelines (middleware — Core-only, no feature project) | [`foundation/Pipelines/src/Core/EXTENSION_POINTS.md`](foundation/Pipelines/src/Core/EXTENSION_POINTS.md) |
| Tasks (startup / recurring / background tasks) | [`foundation/Tasks/src/Elsa.Tasks/EXTENSION_POINTS.md`](foundation/Tasks/src/Elsa.Tasks/EXTENSION_POINTS.md) |
| Serialization (JSON converter sources) | [`foundation/Serialization/src/SystemText/EXTENSION_POINTS.md`](foundation/Serialization/src/SystemText/EXTENSION_POINTS.md) |
| Locking (distributed lock provider) | [`foundation/Locking/src/FileSystem/EXTENSION_POINTS.md`](foundation/Locking/src/FileSystem/EXTENSION_POINTS.md) |
| Cluster (membership provider, member report sources and the shared schema dormancy check) | [`foundation/Cluster/src/Core/EXTENSION_POINTS.md`](foundation/Cluster/src/Core/EXTENSION_POINTS.md) |
| Modularity API (shell feature-management surface; feature-catalog contributors and activation guards) | [`foundation/Modularity/src/Api/EXTENSION_POINTS.md`](foundation/Modularity/src/Api/EXTENSION_POINTS.md) |
| Attention (contributors and aggregation) | [`modules/Attention/src/Core/EXTENSION_POINTS.md`](modules/Attention/src/Core/EXTENSION_POINTS.md), [`modules/Attention/src/Api/EXTENSION_POINTS.md`](modules/Attention/src/Api/EXTENSION_POINTS.md) |

### Expressions

| Domain | Catalog |
|---|---|
| Expressions (evaluator + descriptor providers) | [`foundation/Expressions/src/Elsa.Expressions/EXTENSION_POINTS.md`](foundation/Expressions/src/Elsa.Expressions/EXTENSION_POINTS.md) |
| Expressions API (descriptor projections and capability declaration) | [`foundation/Expressions/src/Api/EXTENSION_POINTS.md`](foundation/Expressions/src/Api/EXTENSION_POINTS.md) |
| JavaScript expressions (host functions, .NET-usage analysis, script analyzers) | [`foundation/Expressions/src/JavaScript/Elsa.Expressions.JavaScript/EXTENSION_POINTS.md`](foundation/Expressions/src/JavaScript/Elsa.Expressions.JavaScript/EXTENSION_POINTS.md) |
| JavaScript rendering (declaration contributors) | [`foundation/Expressions/src/JavaScript/Rendering/Elsa.Expressions.JavaScript.Rendering/EXTENSION_POINTS.md`](foundation/Expressions/src/JavaScript/Rendering/Elsa.Expressions.JavaScript.Rendering/EXTENSION_POINTS.md) |
| Liquid expressions (rendering lifecycle) | [`foundation/Expressions/src/Liquid/EXTENSION_POINTS.md`](foundation/Expressions/src/Liquid/EXTENSION_POINTS.md) |

### HTTP

| Domain | Catalog |
|---|---|
| HTTP (route table, body parsing, response content) | [`modules/Http/src/Elsa.Http/EXTENSION_POINTS.md`](modules/Http/src/Elsa.Http/EXTENSION_POINTS.md) |

### API

| Domain | Catalog |
|---|---|
| API Capabilities (typed operational Sources and deterministic catalog replacement) | [`foundation/Api/src/Capabilities/Elsa.Api.Capabilities/EXTENSION_POINTS.md`](foundation/Api/src/Capabilities/Elsa.Api.Capabilities/EXTENSION_POINTS.md) |
| API endpoint layer (failure pipeline, endpoint composition contracts, unload-safety enforcement) | [`foundation/Api/src/EXTENSION_POINTS.md`](foundation/Api/src/EXTENSION_POINTS.md) |

### Agent and Identity

| Domain | Catalog |
|---|---|
| Elsa AI (sessions, policy, context, proposals, provider facade, audit, session record store and durable recovery) | [`modules/AI/src/Core/EXTENSION_POINTS.md`](modules/AI/src/Core/EXTENSION_POINTS.md) |
| Assistant EF session record store and durable audit (opt-in assistant recovery) | [`modules/AI/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md`](modules/AI/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md) |
| Agent model providers | [`modules/Agent/src/Core/EXTENSION_POINTS.md`](modules/Agent/src/Core/EXTENSION_POINTS.md) |
| Connection-backed agent model contributors | [`modules/Agent/src/Connections/EXTENSION_POINTS.md`](modules/Agent/src/Connections/EXTENSION_POINTS.md) |
| Agent EF sources | [`modules/Agent/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md`](modules/Agent/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md) |
| Anthropic agent connections | [`modules/Agent/src/Anthropic/EXTENSION_POINTS.md`](modules/Agent/src/Anthropic/EXTENSION_POINTS.md) |
| Azure OpenAI agent connections | [`modules/Agent/src/AzureOpenAI/EXTENSION_POINTS.md`](modules/Agent/src/AzureOpenAI/EXTENSION_POINTS.md) |
| OpenAI agent connections | [`modules/Agent/src/OpenAI/EXTENSION_POINTS.md`](modules/Agent/src/OpenAI/EXTENSION_POINTS.md) |
| Agent authoring and immutable compilation | [`modules/Agent/src/Design/EXTENSION_POINTS.md`](modules/Agent/src/Design/EXTENSION_POINTS.md) |
| Agent authoring API | [`modules/Agent/src/Api/EXTENSION_POINTS.md`](modules/Agent/src/Api/EXTENSION_POINTS.md) |
| Foundation Identity external authentication | [`modules/Identity/src/ExternalAuthentication/Core/EXTENSION_POINTS.md`](modules/Identity/src/ExternalAuthentication/Core/EXTENSION_POINTS.md) |
| Foundation Identity managed OpenID Connect | [`modules/Identity/src/ExternalAuthentication/Oidc/EXTENSION_POINTS.md`](modules/Identity/src/ExternalAuthentication/Oidc/EXTENSION_POINTS.md) |
| Foundation Identity (authentication providers, IAM contracts, permissions, ownership capabilities) | [`foundation/Identity/src/Core/EXTENSION_POINTS.md`](foundation/Identity/src/Core/EXTENSION_POINTS.md) |
| Foundation Identity ASP.NET Core Identity EF adapter (opt-in framework stores, authentication, session invalidation, and seeding over the shared EF authority) | [`modules/Identity/src/AspNetCoreIdentity/EntityFrameworkCore/EXTENSION_POINTS.md`](modules/Identity/src/AspNetCoreIdentity/EntityFrameworkCore/EXTENSION_POINTS.md) |
| Foundation Identity EF persistence (opt-in complete IAM authority and provider-configuration backend; OpenIddict boundary) | [`modules/Identity/src/Persistence/EntityFrameworkCore/README.md`](modules/Identity/src/Persistence/EntityFrameworkCore/README.md) |
| Foundation Data Protection (the host's key ring: fixed application name, opt-in EF key store, certificate at rest, startup warnings) | [`foundation/DataProtection/src/EntityFrameworkCore/EXTENSION_POINTS.md`](foundation/DataProtection/src/EntityFrameworkCore/EXTENSION_POINTS.md) |
| Assistant workflow module (bounded graph explanation and reviewed designer position changes; broader authoring/troubleshooting tracked in #3442) | [`modules/AI/src/Workflows/Elsa.AI.Workflows/EXTENSION_POINTS.md`](modules/AI/src/Workflows/Elsa.AI.Workflows/EXTENSION_POINTS.md) |
| Assistant workflow runtime module (read-only Executable and Run context and tools, Runtime-side; spec 1193 slices F and G) | [`modules/AI/src/Workflows/Runtime/EXTENSION_POINTS.md`](modules/AI/src/Workflows/Runtime/EXTENSION_POINTS.md) |

### Integrations

| Domain | Catalog |
|---|---|
| Integrations SDK (connector activities, named HTTP client auth scope) | [`modules/Integrations/src/Sdk/Elsa.Integrations.Sdk/EXTENSION_POINTS.md`](modules/Integrations/src/Sdk/Elsa.Integrations.Sdk/EXTENSION_POINTS.md) |

### Secrets

| Domain | Catalog |
|---|---|
| Secrets core (contracts — manager, resolver, repository, store, type and scope providers, audit sink) | [`modules/Secrets/src/Core/EXTENSION_POINTS.md`](modules/Secrets/src/Core/EXTENSION_POINTS.md) |
| Secrets (default services + shell feature registration) | [`modules/Secrets/src/Elsa.Secrets/EXTENSION_POINTS.md`](modules/Secrets/src/Elsa.Secrets/EXTENSION_POINTS.md) |
| Secrets Entity Framework Core persistence (the Secrets persistence family under ADR 0073) | [`modules/Secrets/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md`](modules/Secrets/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md) |

### Connections

| Domain | Catalog |
|---|---|
| Connections core (provider-neutral contracts — repository, manager, resolver, credential sources, auth schemes, `SensitiveValue`) | [`modules/Connections/src/Core/EXTENSION_POINTS.md`](modules/Connections/src/Core/EXTENSION_POINTS.md) |
| Connections (default services, http type, built-in schemes, named credentials, REST API and OAuth callback) | [`modules/Connections/src/Elsa.Connections/EXTENSION_POINTS.md`](modules/Connections/src/Elsa.Connections/EXTENSION_POINTS.md) |
| Connections EF persistence (scoped metadata, version checks, secret references and consumer-owned contexts) | [`modules/Connections/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md`](modules/Connections/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md) |
| Connections Design (publish gate) | [`modules/Connections/src/Design/EXTENSION_POINTS.md`](modules/Connections/src/Design/EXTENSION_POINTS.md) |
| Connections Workflows (http applicator + secret mask) | [`modules/Connections/src/Workflows/EXTENSION_POINTS.md`](modules/Connections/src/Workflows/EXTENSION_POINTS.md) |

### Paced Calls

| Domain | Catalog |
|---|---|
| Paced Calls core (endpoints, call handlers, retry and pacing rules, store) | [`modules/PacedCalls/src/Core/EXTENSION_POINTS.md`](modules/PacedCalls/src/Core/EXTENSION_POINTS.md) |
| Paced Calls (activity, worker) | [`modules/PacedCalls/src/Elsa.PacedCalls/EXTENSION_POINTS.md`](modules/PacedCalls/src/Elsa.PacedCalls/EXTENSION_POINTS.md) |
| Paced Calls over HTTP | [`modules/PacedCalls/src/Http/EXTENSION_POINTS.md`](modules/PacedCalls/src/Http/EXTENSION_POINTS.md) |
| Paced Calls API | [`modules/PacedCalls/src/Api/EXTENSION_POINTS.md`](modules/PacedCalls/src/Api/EXTENSION_POINTS.md) |
| Paced Calls EF persistence | [`modules/PacedCalls/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md`](modules/PacedCalls/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md) |

### Persistence

| Domain | Catalog |
|---|---|
| Provider-neutral persistence scope | [`IPersistenceAccessContextAccessor`](foundation/Persistence/src/Core/Contracts/IPersistenceAccessContextAccessor.cs) |
| Entity Framework persistence policy (history table, provider guard, migrate vs validate; shared policy under ADR 0073) | [`foundation/Persistence/src/EntityFrameworkCore/EXTENSION_POINTS.md`](foundation/Persistence/src/EntityFrameworkCore/EXTENSION_POINTS.md) |

### Activities

| Domain | Catalog |
|---|---|
| Activities flowchart (scoped execution seam + runtime composite activity contracts + gateway policy contract) | [`modules/Activities/src/Flowchart/EXTENSION_POINTS.md`](modules/Activities/src/Flowchart/EXTENSION_POINTS.md) |
| Activities runtime hosting (CLR type registration and secret contracts) | [`ActivitiesRuntimeHostingFeature`](modules/Activities/src/Runtime/Hosting/ActivitiesRuntimeHostingFeature.cs) |
| DispatchWorkflow authoring and classic compatibility | [`modules/Activities/src/DispatchWorkflow/Runtime/EXTENSION_POINTS.md`](modules/Activities/src/DispatchWorkflow/Runtime/EXTENSION_POINTS.md) |
| DispatchWorkflow design (options and executable-pin contribution) | [`modules/Activities/src/DispatchWorkflow/Design/EXTENSION_POINTS.md`](modules/Activities/src/DispatchWorkflow/Design/EXTENSION_POINTS.md) |
| Activities HTTP (synchronous-response sink seam; HttpEndpoint/WriteHttpResponse + inbound middleware) | [`modules/Http/src/Elsa.Activities.Http/EXTENSION_POINTS.md`](modules/Http/src/Elsa.Activities.Http/EXTENSION_POINTS.md) |
| Activities sequence (runtime composite activity contracts) | [`modules/Activities/src/Sequence/EXTENSION_POINTS.md`](modules/Activities/src/Sequence/EXTENSION_POINTS.md) |
| Activities compensation — CompensationScope (step and compensation slots, `Done`/`Compensated` outcomes, scheduling metadata; structure handler and Draft validator contributions) | [`modules/Activities/src/Compensation/EXTENSION_POINTS.md`](modules/Activities/src/Compensation/EXTENSION_POINTS.md) |
| Activities control-flow — If branch (Then/Else slots, True/False outcomes; `IActivityStructureHandler` contribution) | [`modules/Activities/src/ControlFlow/If/EXTENSION_POINTS.md`](modules/Activities/src/ControlFlow/If/EXTENSION_POINTS.md) |
| Activities control-flow — Switch branches (per-case + default slots; `IActivityStructureHandler` contribution) | [`modules/Activities/src/ControlFlow/Switch/EXTENSION_POINTS.md`](modules/Activities/src/ControlFlow/Switch/EXTENSION_POINTS.md) |
| Activities control-flow — While loop (body slot, `Done` outcome, per-iteration `IterationId`; structure handler contribution) | [`modules/Activities/src/ControlFlow/While/EXTENSION_POINTS.md`](modules/Activities/src/ControlFlow/While/EXTENSION_POINTS.md) |
| Activities control-flow — Do loop (body slot, `Break`/`Done` outcomes, per-iteration `IterationId`; structure handler contribution) | [`modules/Activities/src/ControlFlow/Do/EXTENSION_POINTS.md`](modules/Activities/src/ControlFlow/Do/EXTENSION_POINTS.md) |
| Activities control-flow — For loop (counted iteration; structure handler + consumed runtime extensions) | [`modules/Activities/src/ControlFlow/For/EXTENSION_POINTS.md`](modules/Activities/src/ControlFlow/For/EXTENSION_POINTS.md) |
| Activities control-flow — ForEach loop (collection iteration; structure handler + runtime seam dependencies) | [`modules/Activities/src/ControlFlow/ForEach/EXTENSION_POINTS.md`](modules/Activities/src/ControlFlow/ForEach/EXTENSION_POINTS.md) |
| Activities control-flow — ParallelForEach loop (collection items side by side; structure handler contribution) | [`modules/Activities/src/ControlFlow/ParallelForEach/EXTENSION_POINTS.md`](modules/Activities/src/ControlFlow/ParallelForEach/EXTENSION_POINTS.md) |
| Activities control-flow — Parallel branches (fan-out/join; consumed runtime extension points + structure handler) | [`modules/Activities/src/ControlFlow/Parallel/EXTENSION_POINTS.md`](modules/Activities/src/ControlFlow/Parallel/EXTENSION_POINTS.md) |
| Activities design — reconciliation sources | [`modules/Activities/src/Design/Reconciliation/Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md`](modules/Activities/src/Design/Reconciliation/Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md) |
| Activities design — CLR reconciliation source contribution | [`modules/Activities/src/Design/Reconciliation/Clr/EXTENSION_POINTS.md`](modules/Activities/src/Design/Reconciliation/Clr/EXTENSION_POINTS.md) |
| Activities design — JSON reconciliation source contribution | [`modules/Activities/src/Design/Reconciliation/Json/EXTENSION_POINTS.md`](modules/Activities/src/Design/Reconciliation/Json/EXTENSION_POINTS.md) |
| Activities design — persistence replacement (Entity Framework Core) | [`modules/Activities/src/Design/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md`](modules/Activities/src/Design/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md) |
| Activities design API — catalog, availability and static public provider diagnostics | [`modules/Activities/src/Design/Api/EXTENSION_POINTS.md`](modules/Activities/src/Design/Api/EXTENSION_POINTS.md) |
| Activities graph design — authoring provider, compiler, dependency discovery, and reference rewriting | [`modules/Activities/src/Graph/Design/EXTENSION_POINTS.md`](modules/Activities/src/Graph/Design/EXTENSION_POINTS.md) |
| Activities graph runtime — compiled graph activity consumer and transient activation | [`modules/Activities/src/Graph/Runtime/EXTENSION_POINTS.md`](modules/Activities/src/Graph/Runtime/EXTENSION_POINTS.md) |
| Activities BPMN Core (authored-document refusal) | [`modules/Bpmn/src/Core/EXTENSION_POINTS.md`](modules/Bpmn/src/Core/EXTENSION_POINTS.md) |
| Activities BPMN design (authored structures and draft validation) | [`modules/Bpmn/src/Design/EXTENSION_POINTS.md`](modules/Bpmn/src/Design/EXTENSION_POINTS.md) |
| Activities BPMN interchange (document importer and exporter replacement) | [`modules/Bpmn/src/Interchange/EXTENSION_POINTS.md`](modules/Bpmn/src/Interchange/EXTENSION_POINTS.md) |

### Workflows

| Domain | Catalog |
|---|---|
| Workflow dashboard — portfolio and retained run health queries | [Workflow dashboard catalog](modules/Workflows.Dashboard/src/Core/EXTENSION_POINTS.md) |
| Workflows design — model, activity-input option providers, draft lifecycle events, commands, safe folder deletion | [`modules/Workflows/src/Design/Api/EXTENSION_POINTS.md`](modules/Workflows/src/Design/Api/EXTENSION_POINTS.md) |
| Workflows design — draft validators | [`modules/Workflows/src/Design/Validations/Elsa.Workflows.Design.Validations/EXTENSION_POINTS.md`](modules/Workflows/src/Design/Validations/Elsa.Workflows.Design.Validations/EXTENSION_POINTS.md) |
| Workflows design — reconciliation sources | [`modules/Workflows/src/Design/Reconciliation/Elsa.Workflows.Design.Reconciliation/EXTENSION_POINTS.md`](modules/Workflows/src/Design/Reconciliation/Elsa.Workflows.Design.Reconciliation/EXTENSION_POINTS.md) |
| Workflows design — JSON reconciliation source contribution and catalog reader/writer | [`modules/Workflows/src/Design/Reconciliation/Json/EXTENSION_POINTS.md`](modules/Workflows/src/Design/Reconciliation/Json/EXTENSION_POINTS.md) |
| Workflows design — persistence commands and stores (opt-in EF Core) | [`modules/Workflows/src/Design/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md`](modules/Workflows/src/Design/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md) |
| Workflows publishing engine — compiler, slot authority/policy/preflight, publication activation, compilation fan-in, and activity-template registries | [`modules/Workflows/src/Publishing/Elsa.Workflows.Publishing/EXTENSION_POINTS.md`](modules/Workflows/src/Publishing/Elsa.Workflows.Publishing/EXTENSION_POINTS.md) |
| Workflows publishing API — HTTP endpoints, transport authorization, and activity-draft publish/test-run | [`modules/Workflows/src/Publishing/Api/EXTENSION_POINTS.md`](modules/Workflows/src/Publishing/Api/EXTENSION_POINTS.md) |
| Workflows publishing core — authority and projection contracts | [`modules/Workflows/src/Publishing/Core/EXTENSION_POINTS.md`](modules/Workflows/src/Publishing/Core/EXTENSION_POINTS.md) |
| User Tasks (forms, work ownership, history and recovery) | [User Tasks](docs/user-tasks.md) |
| Workflows runtime contracts (publication, execution, and storage boundaries) | [Runtime Core contracts](engine/src/Runtime/Core/Contracts/) |
| Runtime History (engine reads and retained run activity evidence) | [Runtime API catalog](modules/Workflows/src/Runtime/Api/Elsa.Workflows.Runtime.Api/Runs/EXTENSION_POINTS.md) |
| Workflows runtime — HTTP endpoint behaviour | [`modules/Http/src/Elsa.Workflows.Runtime.Http/EXTENSION_POINTS.md`](modules/Http/src/Elsa.Workflows.Runtime.Http/EXTENSION_POINTS.md) |
| Workflows runtime — engine host (publications on the engine: coordinator, trigger extractor, shell feature; in-process hosting's secret mask and connection admission) | [`engine/src/Serving/EXTENSION_POINTS.md`](engine/src/Serving/EXTENSION_POINTS.md) |
| Workflows runtime — engine API (execution, test runs, executable inspection and retained run details) | [`modules/Workflows/src/Runtime/Api/Elsa.Workflows.Runtime.Api/Runs/EXTENSION_POINTS.md`](modules/Workflows/src/Runtime/Api/Elsa.Workflows.Runtime.Api/Runs/EXTENSION_POINTS.md) |
| Workflows runtime — actor wait and recovery lifecycle | [Durable resumption](docs/runtime-durable-resumption.md) |

### Decisions

| Domain | Catalog |
|---|---|
| Decision compilation and evaluation | [Decisions evaluator](modules/Decisions/src/Elsa.Decisions/EXTENSION_POINTS.md) |
| Decision persistence ports | [Decisions persistence](modules/Decisions/src/Persistence/Core/EXTENSION_POINTS.md) |
| Decision authoring and completed tests | [Decisions design](modules/Decisions/src/Design/EXTENSION_POINTS.md) |
| Decision API and permission contributions | [Decisions API](modules/Decisions/src/Api/EXTENSION_POINTS.md) |
| Workflow publication permissions | [Decisions workflow integration](modules/Decisions/src/Workflows/EXTENSION_POINTS.md) |
| Studio authoring and version selection | [Decisions Studio](modules/Decisions/studio/Elsa.Studio.Decisions/EXTENSION_POINTS.md) |

### Legacy

| Domain | Catalog |
|---|---|
| Elsa3 activities import (JSON source for legacy activity definitions) | [`modules/Elsa3/src/Activities/Design/Import/Elsa3.Activities.Design.Import/EXTENSION_POINTS.md`](modules/Elsa3/src/Activities/Design/Import/Elsa3.Activities.Design.Import/EXTENSION_POINTS.md) |
| Elsa3 activities import publishing (adapter to the activity publisher) | [`modules/Elsa3/src/Activities/Design/Import/Publishing/EXTENSION_POINTS.md`](modules/Elsa3/src/Activities/Design/Import/Publishing/EXTENSION_POINTS.md) |
| Elsa3 JSON reconciliation (folder import at engine start) | [`modules/Elsa3/src/Activities/Design/Import/Reconciliation/EXTENSION_POINTS.md`](modules/Elsa3/src/Activities/Design/Import/Reconciliation/EXTENSION_POINTS.md) |
| Elsa3 mapping (workflow definition import boundary) | [`modules/Elsa3/src/Mapping/EXTENSION_POINTS.md`](modules/Elsa3/src/Mapping/EXTENSION_POINTS.md) |

### Diagnostics

| Domain | Catalog |
|---|---|
| Diagnostics persistence lifecycle (bounded drain, durable acknowledgement, readiness, observability) | [`modules/Diagnostics/src/Persistence/EXTENSION_POINTS.md`](modules/Diagnostics/src/Persistence/EXTENSION_POINTS.md) |
| Structured logs (log store, live feed, sink, source provider) | [`modules/Diagnostics.StructuredLogs/src/Elsa.Diagnostics.StructuredLogs/EXTENSION_POINTS.md`](modules/Diagnostics.StructuredLogs/src/Elsa.Diagnostics.StructuredLogs/EXTENSION_POINTS.md) |
| OpenTelemetry (telemetry store, live feed, ingestor, redactor, trusted OTLP authentication/context, source registry, provider, collector config) | [`modules/Diagnostics.OpenTelemetry/src/Elsa.Diagnostics.OpenTelemetry/EXTENSION_POINTS.md`](modules/Diagnostics.OpenTelemetry/src/Elsa.Diagnostics.OpenTelemetry/EXTENSION_POINTS.md) |

---

## Constitutional basis

- §2.6.1 — the single `IEvent` concept + contribution sub-pattern; intra-domain vs cross-domain contributions; Source vs Contributor naming; sanctioned action-named suffixes (`…Validator`, `…Handler`).
- §2.22.1 — per-domain extension-points catalog (overridable contracts + implementable contributor interfaces + Events section); layer badge convention; Known implementations with intra/cross-domain tags; mandatory maintenance obligation.
- §2.22.2 — this repo-wide extension-points index (pure links, no inline entries).
- §2.24.2 — contributor interface + single aggregating handler (the sanctioned pattern catalog).


## Studio

- [Dashboard native API](modules/Dashboard/src/Api/EXTENSION_POINTS.md)

- [Dashboard definition persistence](modules/Dashboard/src/Persistence/EntityFrameworkCore/EXTENSION_POINTS.md)

- [Dashboard native management](modules/Dashboard/src/Management/EXTENSION_POINTS.md)

- [Dashboard query, resource and authoring contracts](modules/Dashboard/src/Core/EXTENSION_POINTS.md)

- [External sign-in Studio module and standalone management client](modules/Identity/studio/Elsa.Studio.Identity.ExternalAuthentication/README.md)

- [Studio server contracts and frontend lifecycle catalog](studio/src/essentials/Elsa.Studio.Api/EXTENSION_POINTS.md)
- [Activity Definitions collection Tools Slot](modules/Workflows/studio/Elsa.Studio.Workflows/EXTENSION_POINTS.md#activity-definitions-collection-actions)
- [Language-owned expression scope preservation](studio/src/essentials/Elsa.Studio.Api/EXTENSION_POINTS.md#expression-scope-preservation-sdk--elsastudiohosting)
- [API capability contributor catalog](foundation/Api/src/Capabilities/Elsa.Api.Capabilities/EXTENSION_POINTS.md)

- [Workflow inspection authorization](engine/src/Runtime/Inspection/Core/EXTENSION_POINTS.md)

- [Workflow Dashboard source](modules/Dashboard/src/Workflows/Queries/EXTENSION_POINTS.md)

- [Studio Dashboard routes and assistant contributions](modules/Dashboard/studio/Elsa.Studio.Dashboard/EXTENSION_POINTS.md)

- [Assistant Dashboard authoring](modules/AI/src/Dashboard/EXTENSION_POINTS.md)

- [Copilot SDK adapter boundary](modules/AI/src/GitHubCopilot/EXTENSION_POINTS.md)

- [Independent Acme Processing dataset module](modules/Examples/src/Acme.Processing/Module/EXTENSION_POINTS.md)
