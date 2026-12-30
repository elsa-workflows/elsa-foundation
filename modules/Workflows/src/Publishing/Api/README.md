# Workflows Publishing API

`Elsa.Workflows.Publishing.Api` is the supported management-client surface for compiling, preflighting,
publishing, inspecting, unpublishing, restoring, and test-running workflows. It belongs to the Publishing
domain rather than a reference server, so custom Elsa hosts and Elsa Studio can compose the same behavior
without copying endpoints from `Elsa.Workbench`.

The canonical authority decision is [ADR 0043](../../../../../docs/adr/0043-publication-slots-define-start-authority.md).
Use the [Elsa glossary](../../../../../docs/glossary/elsa.md) and
[root glossary](../../../../../docs/glossary/root.md) for shared architecture vocabulary; this README describes
how this module realizes those concepts and does not redefine them.

## Composition

Enable the `WorkflowsPublishingApi` shell feature. It depends on `WorkflowsPublishing` (the endpoint-free
publish + compile engine) and `ApiCapabilities`, and registers only transport: the Publishing HTTP endpoints,
the API capability declarations, transport authorization (`IActivityPublishingAuthorizationContext` over
`HttpContext`), and the activity-draft publish/test-run services. The compiler, publication authority stores,
and the policy/preflight/activation/projection services are supplied by the engine feature via `DependsOn` —
see [the engine README](../Elsa.Workflows.Publishing/README.md). The engine's in-memory stores are useful for tests and single-process
development, but publication authority, policies, and records must be durable in a production host.

For EF Core-backed authority state, reference
`Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore` and compose:

```csharp
services.AddPublishingEntityFrameworkCore(new() { Provider = "Sqlite" });
```

The registration replaces (or, when composed first, prevents) the API feature's in-memory defaults for
`IPublicationRecordStore` and `IPublicationPolicyStore`; it does not couple Publishing to a particular server application.
Activation is not included: the slot ledger is `IWorkflowActivationAuthority`, owned by the Runtime store
family and consumed by Publishing through `IWorkflowActivationCoordinator`.
The host must also compose the Runtime persistence used for executable artifacts, source references, trigger
bindings, and recurring schedules.
Publishing registers no coordinator. The `WorkflowsEngine` feature registers the engine's, and a shell that includes
Publishing without a feature that registers one refuses to start.

The EF module also replaces the process-local activity publication receipt store. Activity publication
requires this durable store and the cross-domain commit command to share one transaction:
an Applied receipt, immutable activity version, definition head, executable template, Source
Reference, layout, and dependency edges become visible together or not at all.

## Cross-domain contributions

- **`IActivitySourceVersionPublisher`** *(Core contract — `Elsa.Activities.Design.Core`)* — `SourceOwnedActivityVersionPublisher`, registered with `TryAddScoped`, closes each source-owned catalog version the activity reconciler contributes into its immutable publication and Runtime template, or refuses it per version with its diagnostics. Catalog: [`Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md`](../../../../Activities/src/Design/Reconciliation/Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md); the provider-backed path is described in [this feature's catalog](EXTENSION_POINTS.md).

## Publication lifecycle

The management flow is capability-oriented but the authority transition is one coordinated Publishing
operation:

1. Resolve intent using `explicit request > workflow policy > host policy`. With no override, publishing
   replaces the `default` slot. Side-by-side publication requires an explicit non-default slot.
2. Compile the candidate and check the owner of the slot. The engine checks HTTP routes when it activates the
   candidate, so a preflight on an engine host lists no trigger claims and no route conflicts (#7676).
3. Prepare inactive trigger-binding and recurring-schedule projections. Prepared rows are not visible to new
   starts, the HTTP route table, or the recurring pump.
4. Activate the slot with compare-and-swap using its expected revision, then switch the prepared serving
   projections to the new publication and retire the replaced projection.
5. The runtime `IWorkflowActivationCoordinator` runs steps 3 and 4: the slot, the serving projections and the source
   references switch in one `IWorkflowActivationSwitch` commit, so a failure, a cancellation or a
   stopped process leaves the slot and its projections agreeing (ADR 0043). The publication records are written after
   that commit and follow the slot through `IPublicationActivator.CompleteAsync` (#2223); a same-version republish
   after such a crash answers once its record is active. Observers refresh only from the final serving state. The engine's
   [README](../Elsa.Workflows.Publishing/README.md) and [extension points](../Elsa.Workflows.Publishing/EXTENSION_POINTS.md) describe the flow in full.
6. Existing executions remain pinned to their immutable executable artifact; unpublishing does not delete that artifact.

Clients should call preflight immediately before publish, display the resolved action/slot and conflicts, and
send `ExpectedPublicationId` when protecting against a stale Studio view. A `409` means the client must refresh
authority state and preflight again; it must not assume that a candidate became active.

Publishing the version a slot already serves is answered with that publication, not created again. When a crash left
that publication's record behind the slot (#2223), the republish first brings the record into line, once the runtime has
made sure the slot's activation serves. Where it does not (its projection is missing, replaced or not switched on, which
only a fault or a manual change leaves), the republish returns `409` with `projection_activation_failed` and changes
nothing; it is never reported as published.

Both preflight responses carry `targetSlotOwner` (`{ sourceKind, sourceId }`) when the resolved slot is live under an
activation source other than publishing, such as an imported or mounted artifact, and `null` when the slot is empty,
unpublished, or already publishing-owned. `canActivate` is false when there are trigger `conflicts` or a
`targetSlotOwner`; `conflicts` itself stays trigger-only. Publish refuses such a slot with the same `409` a refused
activation returned (the `slot_owner_conflict` failure, its detail naming the owner), but before it writes an executable,
source reference, or publication record: ownership transfer is an operator action (ADR 0043).

Trigger conflicts retain their stable `key` and optionally include a readable `descriptor`, such as
`GET /orders/{id}`. Display the descriptor when present and retain the key for correlation. Providers supply only
safe display text; routing metadata such as authorization policy is not exposed. Declaring two channels does not
isolate their HTTP routes: simultaneous exclusive claims still need distinct route surfaces.

When [activation channel configuration](../../../../../engine/src/Runtime/Publications/ActivationChannels/WorkflowsActivationChannelsFeature.cs)
disables ad-hoc channels, both workflow preflight routes and publication reject an undeclared channel with
`400` and `errorCode: channel_not_declared` before publication writes. Read declarations and creation policy from
the Runtime activation-slot list response; a previously existing undeclared slot remains visible.

## HTTP endpoint surface

All routes are relative to the host's Elsa API base path.

| Method | Route | Permission | Purpose |
|---|---|---|---|
| `GET` | `publishing/activities` | `workflows/publishing:read` | List constructable activity catalog rows. |
| `GET` | `publishing/activities/{activityId}/construct` | `workflows/publishing:read` | Construct an activity from a catalog row. |
| `GET` | `publishing/incident-strategies` | `workflows/publishing:read` | List safe incident-strategy descriptors and the effective default publication strategy. |
| `GET` | `publishing/value-conversion/profiles` | `workflows/publishing:read` | List safe value-conversion profiles. |
| `POST` | `publishing/workflows/{versionId}/preflight` | `workflows/publishing:read` | Preflight a saved version and issue a review token. Returns trigger changes/conflicts and any foreign target-slot owner without changing authority. |
| `POST` | `publishing/workflows/preflight` | `workflows/publishing:read` | The same for a supplied workflow snapshot that is not a version yet. |
| `DELETE` | `publishing/workflows/{definitionId}/slots/{slotName}` | `workflows/publishing:manage` | Unpublish the slot authority and its serving projections. |
| `POST` | `publishing/workflows/{definitionId}/slots/{slotName}/restore` | `workflows/publishing:manage` | Restore the latest eligible retired publication with a new authority transition. |
| `GET` | `publishing/publications/{publicationId}` | `workflows/publishing:read` | Read one publication journal record, including the design version it published. |
| `GET` | `publishing/workflows/{definitionId}/policy` | `workflows/publishing:read` | Read the effective workflow/host policy. |
| `PUT` | `publishing/workflows/{definitionId}/policy` | `workflows/publishing:manage` | CAS-update workflow publication policy. |
| `POST` | `publishing/workflows/{versionId}/publish` | `workflows/publishing:manage` | Compile, prepare, CAS-activate, reconcile, and return the publication. |
| `GET` | `publishing/workflows/{versionId}/executable-export` | `workflows/publishing:read` | Download the published executable closure as an attachment. |
| `POST` | `publishing/workflows/{versionId}/test-runs` | `workflows/publishing:manage` | Compile and run a persisted Design version without granting publication authority. |
| `POST` | `publishing/workflows/drafts/test-runs` | `workflows/publishing:manage` | Compile and run a supplied draft snapshot without granting publication authority. |
| `POST` | `publishing/preflight` | `workflows/publishing:read` | Validate Runtime Evidence requirements for supplied executable artifacts. |
| `POST` | `design/activities/drafts/{draftId}/publication-preflight` | `workflows/publishing:read` | Return exact draft/head-bound diagnostics, diff, dependencies, readiness, SemVer choices, and review token. |
| `POST` | `design/activities/drafts/{draftId}/publish` | `workflows/publishing:manage` | Recheck and atomically apply an idempotent reviewed activity publication. |
| `GET` | `design/activities/publications/{idempotencyKey}` | `workflows/publishing:read` | Read the durable activity publication receipt and terminal outcome. |
| `POST` | `publishing/activity-drafts/{draftId}/test-runs` | `workflows/publishing:manage` | Start an activity draft test run. |
| `POST` | `publishing/activity-versions/{versionId}/test-runs` | `workflows/publishing:manage` | Start an activity version test run. |
| `GET` | `publishing/activity-versions/{versionId}/test-runs/idempotency/{idempotencyKey}` | `workflows/publishing:manage` | Resolve a version test run by its idempotency key. |
| `GET` | `publishing/activity-test-runs/{testRunId}` | `workflows/publishing:manage` | Read an activity test run. |
| `GET` | `publishing/activity-drafts/{draftId}/test-runs/idempotency/{idempotencyKey}` | `workflows/publishing:manage` | Resolve an activity test run by its draft-scoped idempotency key. |
| `POST` | `publishing/activity-test-runs/{testRunId}/cancel` | `workflows/publishing:manage` | Request cancellation of an activity test run. |

The version route excludes the reserved literal `drafts`, so the two test-run routes cannot overlap.

Activation-slot reads are runtime-owned: `GET /runtime/workflows/activation-slots/{definitionId}` and
`GET /runtime/workflows/activation-slots/{definitionId}/{slotName}` are served by `Elsa.Workflows.Runtime.Api`.
Publishing keeps the two slot lifecycle commands above, advertised as the `publication-slot-unpublish` and
`publication-slot-restore` relations so a capability-driven client can still derive their URLs now that the
`publication-slots` relation those reads used to share is gone. Their responses may include the publication
journal view. The runtime view is unjoined by design, so a client that needs the design version behind an
occupied slot resolves the runtime slot first and then, for an entry whose `sourceKind` is publishing, follows
its `activeActivationId` through `GET publishing/publications/{publicationId}` (the `publication-record`
relation). An id that names no record answers `404` problem details, so a failed lookup is never read as "no
version".

Activity publication clients must preflight immediately before publish and submit the returned
opaque review token, one exact offered version, and a caller-stable idempotency key. Replaying the
same operation identity returns the recorded receipt without another publication. `Stale` requires
a new preflight; `OutcomeUnknown` requires receipt reconciliation before choosing a new key.

## Failure and recovery expectations

- Policy errors and malformed requests return `400`; stale expected authority, preflight conflicts, and losing
  CAS transitions return `409`; missing Design/publication resources return `404`.
- Publication records expose pending/failed lifecycle facts. A host must retain them long enough for operational
  diagnosis; HTTP success must not be synthesized while projections are only partially switched.
- Unpublish and restore use the same revisioned slot lifecycle and projection compensation rules as publish.
- The engine reads the HTTP routes from the active publications, through the HTTP module's trigger index; Publishing
  does not reference the HTTP or Scheduling modules.

### Problem codes

A `400`, `409` or `503` raised on the preflight, publish, slot restore, slot unpublish, or policy routes carries a
machine-readable failure code, additive to the module's established problem shape (RFC 7807 fields plus the
FastEndpoints-era `traceId` and `errors` extensions): a top-level `errorCode` string, positioned after
`instance`. A problem with no failure code (a `404`, or a plain `400` argument error) omits the member
entirely rather than sending it as `null`; existing clients that don't look for `errorCode` see no difference
in the rest of the payload. Every code below is defined once, in `PublicationFailureCodes`, and used verbatim
at every raise and map site (issue #1699).

| `errorCode`                     | Status | Meaning / what to do                                                                                  |
|----------------------------------|--------|--------------------------------------------------------------------------------------------------------|
| `slot_owner_conflict`             | 409    | The target slot is owned by another activation source. Ownership transfer is an explicit operator action; publishing cannot take the slot. |
| `slot_revision_conflict`          | 409    | The slot's optimistic revision changed between preflight and activation (or between read and unpublish). Re-run preflight against the current slot and retry. |
| `activation_compensation_failed`  | 409    | Activation failed and its best-effort compensation did not converge. The slot may be in a partially-switched state; check operational diagnostics before retrying. |
| `projection_preparation_failed`   | 409    | Preparing the serving projection (trigger bindings, recurring schedules) failed before activation. Retry once the underlying failure is resolved. |
| `projection_activation_failed`    | 409    | A trigger observer failed after the slot moved, so the activation was reverted; or the slot names an activation whose projection is missing, replaced or not switched on, which only a fault or a manual change leaves; a publish or a same-version republish checks this first. Retry once the observer's failure is resolved; for a slot Publishing owns, unpublish it, then publish again (a slot another source owns is cleared as the diagnostic describes). |
| `publication_activation_failed`   | 409    | Activation failed for a reason not covered by the codes above. See the response `detail` and server logs. |
| `workflow_deleted`                | 409    | The workflow is in the recycle bin. Restore it before publishing it or restoring its slot. |
| `trigger_conflict`                | 409    | Preflight found one or more authoritative trigger conflicts with another active publication. Resolve the conflicting triggers, or target a different slot, before retrying. |
| `publication_snapshot_stale`      | 409    | The supplied preflight/review token is stale, expired, or no longer matches the requested action, slot, or expected publication. Re-run preflight to obtain a current token. |
| `policy_revision_conflict`        | 409    | The publication policy write lost its optimistic revision race. Re-read the policy and retry with its current revision. |
| `expected_publication_mismatch`   | 409    | The slot's active publication no longer matches the request's `expectedPublicationId`. Re-read the slot's current publication and retry, or drop the expectation. |
| `workflow_policy_mismatch`        | 400    | The supplied workflow publication policy is scoped to a different workflow definition. |
| `invalid_host_policy`             | 400    | A host publication policy cannot be scoped to a workflow definition. |
| `explicit_slot_required`          | 400    | The workflow's policy requires an explicit publication slot; the request did not supply one. |
| `invalid_default_slot`            | 400    | The resolved policy's default slot name is missing or blank; configure a default slot name. |
| `unsupported_action`              | 400    | The requested publication action is not supported. |
| `named_slot_required`             | 400    | Side-by-side publication requires a meaningful named slot other than the default slot. |
| `database_unavailable`            | 503    | The database was busy or could not be reached. A `POST` may have been carried out. Publishing the same version again, or withdrawing from the same slot again, is safe: what was published stays published until a request succeeds, and repeating one that did succeed changes nothing. A review token may be used up by then, so preflight again. Starting a Test Run again starts a second one. Every other method gets a `Retry-After`. |

A publication record's `failure.code` (`GET publishing/publications/{publicationId}`) uses the same vocabulary;
`publication_activation_refused`, `publication_interrupted` (the publish stopped before its activation; the next
activation of the slot records it) and `artifact_already_serving` (a same-version publish that lost
a race to a publication already serving the artifact; the request is answered with that publication) are recorded there only and never appear as a
problem response's `errorCode`.

See [the Publishing extension-point catalog](EXTENSION_POINTS.md) for supported replacements and provider work,
and [the feature quickstart](https://github.com/elsa-workflows/elsa-foundation/blob/a2d80de0ff6db876db2948edc91f6ac835a1543a/specs/220-domain-owned-apis/quickstart.md) for the `/foo` to `/bar`
replacement scenario.
