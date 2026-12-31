# Activity Design API

`Elsa.Activities.Design.Api` owns the supported management-client view of installed activity definitions, versions, authoring descriptors, and availability policy. The normalized catalog is the client bootstrap surface for constructing authored activity state; workflow-context evaluation remains in Workflow Design API.

See the [domain-owned API specification](https://github.com/elsa-workflows/elsa-foundation/blob/a2d80de0ff6db876db2948edc91f6ac835a1543a/specs/220-domain-owned-apis/spec.md) and [Elsa glossary](../../../../../docs/glossary/elsa.md) for canonical ownership and terminology.

## Composition

Add `ActivitiesDesignApiFeature` to the active shell together with an Activity Design persistence provider and the reconciliation features that populate its definitions. The feature supplies default availability evaluation, diagnostics projection, and an in-memory availability-settings store; durable hosts should replace that store as appropriate.

The package has no dependency on `Elsa.Workbench`. Custom hosts expose the same routes by composing the feature in their own shell. `ActivitiesDesignApiFeature.MapEndpoints` maps the routes, which are ordinary ASP.NET Core Minimal API endpoints with standard route, authorization, API Explorer, and OpenAPI metadata.

The independent activity-data context route adds authorized metadata analysis at
`POST /design/activities/drafts/{draftId}/activity-data/context`. It requires the shared
`WorkflowDesignValidations` authority (and its Events dependency), preserves private provider-payload
authorization, and analyzes persisted/current snapshots without writing them. Provider-owned graph
projection and serialized-shape contributions supply the same facts used by headless publication.

Draft validation always composes `ActivityDataSelectionDraftValidator` around the configured provider
validator. `DataSelectionDraftValidationRegistration` checks the wrapper at registration/resolution and,
when Tasks runs, once per shell activation as an `IStartupTask`; it registers no recurring job. The shared
analyzer's separate Prepare-phase check requires exactly one scoped authority. See
[EXTENSION_POINTS.md](EXTENSION_POINTS.md) for ownership, lifetimes and replacement rules.

Request and response types are internal: clients use the HTTP contract, not these .NET types. Only the feature and the seams in [EXTENSION_POINTS.md](EXTENSION_POINTS.md) are public. The package supplies its own source-generated JSON metadata and keeps providers, stores and services outside endpoint and OpenAPI metadata, so that a retired feature generation can release its endpoint, DI, serializer and API-description state.

Complete unsaved graph proposals use `POST /design/activities/drafts/{draftId}/candidate-validation`
(`activity-draft-candidate-validation`). This request runs the normal contract/provider and shared
read validators without saving the draft or a validation receipt. It requires the exact active revision,
design ownership, payload visibility, provider authoring authority and current catalog. Authority and
revision changes during validation refuse the result. Existing custom authoring-service implementations
without this optional operation return `unavailable`.

A draft with a credential in one of its activities is refused before it is stored (422, `activity.draft.refused`), by
the same rule as a workflow definition. So is a draft whose activities can't be checked, because one can't be read or
has no list of inputs or outputs. A draft without a readable root activity is stored; publishing refuses it. An upgrade
plan rewrites the versions in stored drafts without this check; publishing refuses a credential that this brings to light.

## Supported route areas

| Area | Routes |
|---|---|
| Authoring catalog | `GET /design/activities/catalog?availability=addable|all` |
| Availability | `GET/PUT /design/activities/availability/settings`, `GET /design/activities/availability/diagnostics` |
| Definitions | Definition list/get/create/update/archive/restore, archived-only listing, picker, recommendation, drafts, versions, and fork preview under `/design/activities/definitions` |
| Drafts | Draft get/create/replace/presentation/conflict-copy/validate/migrate/discard/diff and contract proposals under `/design/activities/drafts` |
| Activity data context | `POST /design/activities/drafts/{draftId}/activity-data/context` |
| Versions | Version get/diff/dependencies and retire/restore/revoke under `/design/activities/versions` |
| Forks | Candidate apply and idempotency status under `/design/activities/fork-candidates` and `/design/activities/forks` |
| Upgrade plans | Create/get/apply/receipt/refresh under `/design/activities/upgrade-plans` |

The original management operations are listed in the historical [38-route manifest](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/166-activities-design-api-migration/contracts/activities-design-route-manifest.md); additive activity-data context, definition archive, and definition restore operations are listed above and covered by their owning endpoint/security contracts.

`DELETE /design/activities/definitions/{definitionId}` requires `activities/design:manage` and archives only Design-owned definitions. Archiving is idempotent, hides the definition from the normal management collection and recommended picker (including collection pages opened from an earlier snapshot), and blocks further authoring and publication. It preserves drafts, immutable versions, exact-version reads, and existing workflow references; it does not hard-delete records.

`GET /design/activities/definitions?archivedOnly=true` lists archived definitions for authorized management users. `POST /design/activities/definitions/{definitionId}/restore` requires `activities/design:manage` and idempotently returns a Design-owned definition to the normal collection and, when it still has a recommended version, the recommended picker. Restore does not change drafts, version lifecycle, recommendations, executable artifacts, or workflow references. Collection cursors are bound to the archived-only filter; a restored definition is excluded from archived results even when a caller presents an older archived cursor.

Catalog and read operations declare exactly `activities/design:read`; management operations declare exactly `activities/design:manage`. Foundation Identity owns normalized-principal trust, `manage`-satisfies-`read`, wildcard matching, replaceable evaluation, tenant/resource handlers, and the standard `401`/`403` boundary. Wildcard is evaluator-level grant compatibility and is not endpoint-owned policy metadata. Transport errors preserve the reviewed RFC 7807 contract through the owner-local Minimal API mapping.

The default catalog returns addable activities. `availability=all` is the diagnostic/administrative view and includes unavailable entries with their reason; it does not change availability.

Catalog items and version details carry a `provenance` object (`sourceKind`, `sourceId`, `featureId`) identifying the reconciliation source that contributed the definition version and — for CLR-provided activities — the shell feature that provides the activity type (issue #1164). `featureId` is resolved best-effort at read time (`activityTypeKey` → well-known type registry → assembly → runtime feature catalog) and is `null` for non-CLR rows or when attribution is unavailable; a non-null `featureId` may name a feature that is not enabled in the current composition, which is the "enable feature X to use this activity" signal for headless clients. Built-in engine intrinsics have no provenance.

Each catalog input carries `isSensitive` and `isCredential`, the activity's sensitivity declaration, always present and `false` for an input that declares nothing and for every engine-intrinsic input; a credential input is sensitive too.

Each catalog input also carries `tier`: `essential`, `optional`, `setting`, or `null`. It is presentation only at runtime. CLR authors set `[ActivityInput(Tier = InputTier.Optional)]`; JSON catalogs and the descriptor/version API set `InputDefinition.Tier` to the same strings (`ActivityInputTiers`). When the activity does not declare a tier, the catalog writes `tier: null` and the client applies its own default. Unknown stored strings are not echoed: a value that is not one of those three (a typo, a future name, or empty) is dropped to `null` the same way, so the client never sees an unrecognized tier.

## What errors may disclose

Problem Details and diagnostics never carry secrets, captured sensitive values, provider payloads, stack traces or
another tenant's data. On the authoring routes, clients branch on `errorCode`, not on `title` or `detail`; the catalog,
availability and authoring-capabilities routes, and any request that fails to bind, get an older problem body without it. `404` means absent within the caller's
authorized scope and does not confirm that a hidden resource exists. `403` stays generic.

## Extension points

See [EXTENSION_POINTS.md](EXTENSION_POINTS.md) and the [reconciliation extension catalog](../Reconciliation/Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md).
