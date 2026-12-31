# Extension points — Activity Design API

`ActivitiesDesignApiFeature` is the host-independent composition root for the supported Activity Design management-client routes documented in [README.md](README.md). It does not depend on `Elsa.Workbench`.

## Endpoint composition

Hosts compose `ActivitiesDesignApiFeature`, whose `MapEndpoints` maps the complete surface as standard ASP.NET Core endpoints. Endpoint classes and request and response types are internal.

The feature registers owner-local source-generated JSON metadata and dynamic API Explorer refresh. Providers, stores, authorization adapters, and compiler-generated delegate state remain outside endpoint/OpenAPI metadata so a removed feature generation can be collected.

The owner contributes `activities/design:read`, `activities/design:manage`, `activities/design:author`, and `activities/design/provider-payload:read` to the Foundation Identity catalog. Route metadata uses only the read/manage action appropriate to the operation. The author-provider and provider-payload actions remain inner resource decisions through the authorization context seams below; permission implication and wildcard grants remain evaluator-owned.

## Replacement contracts

| Contract | Default | Purpose |
|---|---|---|
| `IActivityDefinitionStore` | Persistence-provider implementation | Definition reads used by catalog, definition, and diagnostics endpoints. |
| `IActivityDefinitionVersionStore` | Persistence-provider implementation | Version and normalized descriptor reads. |
| `IActivityAvailabilityEvaluator` | `DefaultActivityAvailabilityEvaluator` | Applies host include/exclude policy to catalog entries. |
| `IActivityAvailabilityDiagnosticsProjector` | `DefaultActivityAvailabilityDiagnosticsProjector` | Produces stable explanations for unavailable activities. |
| `IActivityAvailabilitySettingsStore` | `InMemoryActivityAvailabilitySettingsStore` | Stores API-managed availability settings; durable providers may replace it. |
| `IActivityFeatureAttributionResolver` | `ActivityFeatureAttributionResolver` | Best-effort resolution of the shell feature providing an activity class (the `featureId` in catalog/version `provenance`). The default looks up the class's assembly in the runtime feature catalog and returns `null` when the composition has no such catalog. |
| `IActivityAuthoringCatalogReader` | `ActivityAuthoringCatalogReader` | The activities the designer offers, for a `ListActivityAuthoringCatalog` request: the addable ones, or all of them (`ActivityCatalogAvailability`). |
| `IActivityAuthoringContextAsync` / `IActivityDependencyContextAsync` | `HttpContextActivityDesignAuthorizationContext` | Async request authorization seams for authoring, provider payload, management, and tenant-scoped dependency decisions. They are replacement contracts backed by Foundation Identity, and both resolve to the same per-request instance; provider-specific rules receive an `ActivityProviderAuthorizationResource`, which a host's `IPermissionResourceHandler` can match to allow or deny `activities/design:author` and `activities/design/provider-payload:read` per provider. |

These are single-owner seams. Replace them through DI; do not register competing implementations and rely on resolution order.

### `IActivityAuthoringCatalog` *(Contract — `Elsa.Activities.Design.Core`)*

| Contract | Default | Purpose |
|---|---|---|
| `IActivityAuthoringCatalog` | `HttpActivityAuthoringCatalog` (`internal sealed`) | The actor-gated authoring catalog for consumers that may couple only to `.Core` contracts, such as the assistant's workflow context (spec 1193, FR-003). |

- **Signature:** [`IActivityAuthoringCatalog`](../Core/Contracts/IActivityAuthoringCatalog.cs):
  `CanReadAsync(): ValueTask<bool>` and `ListAsync(): ValueTask<ActivityAuthoringCatalogResult>`, with the
  [Core models](../Core/Models/ActivityAuthoringCatalogEntry.cs) `ActivityAuthoringCatalogResult`,
  `ActivityAuthoringCatalogEntry` and `ActivityAuthoringCatalogInput`, and `ActivityAuthoringCatalogUnavailableException`.
- **When to override:** a host whose activity authority is not the request principal's `activities/design:read` grant, or
  whose designer catalog is not `IActivityAuthoringCatalogReader`, replaces it so `.Core` consumers see the same catalog
  and gate the designer applies. Replacing only the catalog reader is usually enough, because the default reads through it.

`ListAsync` and `CanReadAsync` accept no principal, permission string or tenant. The default applies the designer's own
gate: the normalized request principal must hold `activities/design:read` in its tenant, checked through
`IPermissionAuthorizationService` with the current request (`HttpContext`) as the resource, as the catalog route's
policy handler has: the same principal and tenant. During an assistant turn the current request is the assistant's own (for
example its messages request), so a host `IPermissionResourceHandler` keyed on route or path sees the assistant request,
not the catalog route. A missing request, an unnormalized
principal or a refused permission is a denied result with no entries, and no catalog read. An allowed read is the
designer's own `IActivityAuthoringCatalogReader` read with `Availability = All`, projected into Core models: every entry,
addable or not, with `Available`, `AvailabilityReason`, activity type and exact version identity, display data and
declared inputs with `IsRequired`, `IsSensitive`, `IsCredential` and the optional `UiHint` (spec 1193 slice D; Minor,
additive), and the computed `IsMasked`: sensitive, a credential or hinted `password`, which is exactly what the designer
masks. `UiHint` is part of the record's value equality, so two inputs that differ only in their hint are not equal. No
default value or authored binding is carried. The
catalog is not narrowed per actor, because the designer offers no per-actor narrowing; tenant scoping is the stores'.
`CanReadAsync` is the gate alone and reads no entries.

Infrastructure failures, including a cancellation the caller did not request, become
`ActivityAuthoringCatalogUnavailableException` (Core), with a fixed message, the stable code
`activities.catalog.unavailable` and the original cause as `InnerException`. Only the caller's own cancellation propagates.

It is a replacement contract with one implementation per shell, declared in the contract's documentation, as
`IWorkflowDefinitionAuthorizer` is. `EnsureReplacementContract` is not used because its marker attribute lives in
Foundation Identity Core, which this `.Core` does not reference. Duplicates are detected in two places:

- `ActivitiesDesignApiFeature.ConfigureServices` throws when the collection already holds more than one registration,
  so this holds with or without the Tasks feature;
- `ActivityAuthoringCatalogStartupTask` fails startup when a registration added after the feature makes a second one. It
  runs only where the Tasks feature is composed (the feature does not depend on Tasks, because several composed hosts
  omit it). It owns only the configuring collection, so a copied child shell checks its own registrations, and repeated
  configuration keeps one validator. `IWorkflowDefinitionAuthorizer`'s startup validator has the same Tasks condition.

Consumers that resolve `IEnumerable<IActivityAuthoringCatalog>` must fail closed on zero or several implementations, as
the assistant workflow context does by reporting the catalog unavailable. This enumerable consumer of a replacement contract
is the accepted exception that `IWorkflowDefinitionAuthorizer` also uses, so a duplicate added after the Tasks-less
configuration still cannot select an implementation; the assistant-wide gap for existing contracts is #3633. Adding the
contract is **Minor**, additive.

## Provider contributors

| Contract | Kind and registration | Consumer | Known implementation |
|---|---|---|---|
| `IActivityProvider` | Contributor keyed by stable provider identity. Provider features register implementations; `IActivityProviderRegistry` rejects duplicate keys and resolves exact provider/schema pairs. | Activity authoring, validation, migration, and capability projection services. | `GraphActivityProvider` *(cross-domain — Activities Graph Design)*; `AgentActivityProvider` *(cross-domain — Agent Design)*, `GraphActivityProvider` *(cross-domain — Graph Design)* |
| `IActivityProviderDiagnosticCatalog.DiagnosticDescriptors : IReadOnlyList<ActivityProviderDiagnosticDescriptor>` | Optional interface on a registered provider, template compiler or dependency discoverer. Declare at most 128 static public code/message/remediation entries, with optional fixed JSON pointer and action label. An optional `JsonPointerPattern` permits exactly one `{index}` segment (canonical 0–9999) among static alphanumeric pointer segments; unmatched locations fall back to the fixed pointer and all other runtime details stay stripped. Each registry snapshots declarations at registration; no extra DI registration is needed. | `ActivityProviderRegistry`, `ActivityTemplateProviderCompilerRegistry` and `ActivityTemplateDependencyDiscovererRegistry` project recognized codes through the shared sanitizer. | `AgentActivityProvider`, `AgentTemplateCompiler`, `AgentDependencyDiscoverer` *(cross-domain — Agent Design)*, `GraphActivityProvider` *(cross-domain — Graph Design)* |
| `IActivityProviderReferenceRewriter` | Enumerable, provider/schema-aware contributor. Opaque manifests are never rewritten by universal JSON guessing. | Publishing upgrade-plan persistence invokes the matching provider rewriter for exact occurrence replacements. | `GraphActivityProviderReferenceRewriter` *(cross-domain — Activities Graph Design)* |
| `IBuiltInAuthoringDescriptorProvider` | Enumerable. Reserved for engine intrinsics (constitution §E2.8), which have no persisted catalog row. The catalog handler always appends them and never gates them by availability policy. | `ListActivityAuthoringCatalog` merges the contributed descriptors into the available-activity list. | `IntrinsicAuthoringDescriptorProvider` — surfaces the Set Variable and Set Output engine intrinsics (ADR 0045) so the palette can author variable and output assignment. |

Provider packages own these implementations and their feature registrations. The Activity Graph contribution is
documented in its [contributing-feature catalog](../../Graph/Design/EXTENSION_POINTS.md).

Public diagnostic declarations must never derive from authored content, credentials, exceptions or runtime
diagnostic text. The sanitizer uses only the registered explanation/location/action for a recognized code;
runtime subjects, paths, remediation and metadata are discarded. Invalid, ambiguous or undeclared entries
use a plain safe fallback with the technical code retained separately. Messages and remediation are bounded
to 512 characters, pointers to 256 and action labels to 80. The contribution does not grant authorization,
change validation severity or make an invalid draft publishable.

Each authorable manifest schema declares its supported migration sources. The legacy schema-version list applies only
to that same provider; cross-provider migrations must declare exact provider-key and schema-version pairs. Capability
projection reads these declarations without running a migration.

## Sources and reconciliation

### `IActivitySerializedShapeSource` *(Core — `Elsa.Activities.Design.Core`)*

Provider-owned, bounded outgoing serialized metadata for admitted source contracts:
`DescribeResultAsync(IActivityDefinitionVersion admittedVersion, string projectionKey, ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken)`
and `DescribeDeclaredTypeAsync(TypeReference declaredType, string ownerContractIdentity, ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken)`
both return `ValueTask<ActivitySerializedShape?>`. Resource/catalog/disclosure authorization remains with
the caller. Null declines ownership; a matching opaque/missing contract returns Unknown/Unavailable;
multiple matching owners are refused. `DescribeDeclaredTypeAsync` may return `Declared`: advisory members of
the declared type that the stored value does not prove. Consumers treat `Declared` as Unknown unless they offer
authoring help; the Activity Data analyzer returns it only to a query with `IncludeDeclaredMembers`. Providers must not instantiate business values, getters,
attributes/converters or install Runtime aliases to discover fields.

`ClrActivitySerializedShapeSource`, registered scoped by CLR reconciliation with `TryAddEnumerable`, is
the shipped implementation *(cross-domain — CLR reconciliation)*. It binds exact metadata assets (declared-type
shapes, which are advisory, identify assemblies by module version id instead of file hashes) and
the unchanged activity-value profile independently of old catalog hashes, includes typed `$result`
without named Output rows, describes a declared input/variable type's members, or a List, Array, HashSet or Dictionary of
one (members on the item or map value), as advisory `Declared` shapes, and reports every other
declared type, and any selected path below a collection, as profile-unbound. Shared
Workflows Design analysis consumes these facts in API and endpoint-free hosts.

### Mandatory shared draft analysis

`ActivitiesDesignApiFeature` depends on `WorkflowDesignValidations` and wraps the one configured
`IActivityDraftValidator` with scoped `ActivityDataSelectionDraftValidator`. The inner validator's
lifetime is preserved through a keyed registration; provider diagnostics remain, then the same scoped
analysis authority validates the actual provider-owned graph through
`IActivityDataSelectionDocumentProjector`. Missing/ambiguous analyzer or replaced/ambiguous wrapper
fails composition; no optional validation skip is supported. The endpoint-free compiler independently
admits executable material before writes.

`DataSelectionDraftValidationRegistration : IStartupTask` validates the final wrapper registration
once per shell activation when Tasks executes startup tasks. It also checks on registration and every
wrapper resolution, including hosts without the Tasks runner. Copied shells inspect their own service
collection; no recurring/background task is added. The source-context endpoint performs bounded,
authorized, no-store read analysis and never saves a proposed snapshot while browsing.

Activity definitions are populated by Activity Design reconciliation sources, not by `Elsa.Workbench`. Provider modules contribute installed activity metadata through the reconciliation contracts described in [`Reconciliation/EXTENSION_POINTS.md`](../Reconciliation/Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md). Persistence-specific seams are documented in their own catalog:

- [`Persistence/EntityFrameworkCore/EXTENSION_POINTS.md`](../Persistence/EntityFrameworkCore/EXTENSION_POINTS.md)

The catalog endpoint normalizes those stored definitions and applies availability evaluation. Context-sensitive input options deliberately belong to Workflow Design API because they require submitted workflow state and node context.

Canonical ownership is defined in the [domain-owned API spec](https://github.com/elsa-workflows/elsa-foundation/blob/a2d80de0ff6db876db2948edc91f6ac835a1543a/specs/220-domain-owned-apis/spec.md); terminology is defined in the [Elsa glossary](../../../../../docs/glossary/elsa.md).

The catalog reader projects an activity's pinned registration trigger capability through the existing
`ExecutionType` view. Without a matching registration, the stored classification stands. Catalog reads preserve the stored execution type, version, hash and descriptor.
Trigger capability does not prove that a provider registers a start for a particular node, so local placement
guidance remains advisory (#2859).
