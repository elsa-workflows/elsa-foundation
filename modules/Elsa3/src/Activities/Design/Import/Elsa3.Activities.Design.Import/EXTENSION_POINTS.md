# Extension points — Elsa 3 Activity Design Import

The one-way Elsa 3 compatibility boundary. Reusable workflows are analyzed as a collection and
applied only as a reviewed dependency-closed mutation; Runtime never consumes these contracts.

---

## Implementable contributor interfaces

### `IReusableActivityImportMaterializer`

- **Kind:** Design mapping strategy.
- **Purpose:** converts a reviewed collection plan into Activity/Workflow Design mutations.
- **Default implementation:** `Elsa3ReusableActivityImportMaterializer` from `Elsa3.Mapping`.
- **Invariant:** exact planned reference rewrites only; recursive composition is never replaced by separate-workflow execution. A replacement must also build each reusable activity version's `GraphManifest` from the `Body` it returns beside it, because the importer judges the credential-literal rule on `Body` (see Mapped bodies). It returns the reusable versions in publish order: every version after the versions it uses, the versions of one definition ascending.
- **Tenant:** the importer passes the tenant the import writes to (the access scope's, else the request's). Whatever an implementation reads from what is already published, it reads from that tenant only.
- **Mapped bodies:** each `ImportedReusableActivity` carries its mapped workflow state as `Body`, so the importer can admit it before the commit. The importer judges `Body`, not the version's `GraphManifest` (the graph manifest format belongs to the graph activity module, which the import does not reference), so an implementation must build the manifest from that `Body` and put no activity input into it that the body does not hold; a manifest built otherwise is published unjudged. The default implementation builds the payload's `rootActivity` from the body's root in the same call (`ReusableActivityCollectionCredentialLiteralTests` pins it).

### `IReusableActivityImportBlockedItemAnalyzer`

- **Kind:** Design mapping strategy, beside `IReusableActivityImportMaterializer`.
- **Purpose:** converts the plan items an apply left out because a reusable workflow they use was refused, for their own conversion diagnostics only, so one migration `inventory` lists every finding (#6242). The import run calls it when its request sets `AnalyzeBlockedItems` (the migration CLI does; startup reconciliation does not).
- **Default implementation:** `Elsa3ReusableActivityImportMaterializer` from `Elsa3.Mapping`.
- **Invariant:** writes nothing, and the items stay left out. Each diagnostic names its item by `SourceVersionId` metadata. A reference to a reusable that converts reads its converted contract; one that does not reads what its Elsa 3 definition declares, and the routing findings only the converted contract could settle are left out.

### `IReusableActivityTriggerClassifier`

- **Kind:** optional classification port.
- **Purpose:** tells the analyzer whether an Elsa 3 activity type is a trigger, so a reusable workflow is refused (`ELS3-REUSABLE-UNSUPPORTED-START-TRIGGER`) only for a real start trigger; 'Can start workflow' on a non-trigger only picks the flowchart's start node (spec 246 D-6, spec 248).
- **Default implementation:** `Elsa3ReusableActivityTriggerClassifier` from `Elsa3.Mapping`, over the activity map.
- **Invariant:** `null` for a type it does not know; the analyzer treats that, and every flagged activity when no classifier is registered, as a trigger.

### `IElsa3ConverterRevision`

- **Kind:** optional revision port (spec 235 R-8, #3921).
- **Purpose:** tells the analyzer and the mapping which converter revision an import runs at. An imported Elsa 3 version n is numbered `{n}.{R}.0`; above revision 0 its workflow version id, reusable activity version id, draft id and layout id derive from the Elsa 3 source version id and R (`ReusableActivityImportIdentity.WorkflowVersion`, `ActivityVersion`, `ActivityDraft`, `ActivityDraftLayout`), so a converter upgrade re-imports the same Elsa 3 input as new versions beside the earlier ones instead of colliding with them.
- **Default implementation:** `Elsa3ConverterRevision` from `Elsa3.Mapping`, registered with `TryAdd`; without it the import runs at revision 0.
- **Invariant:** revision 0 is the numbering and the identities of every import before revisions existed, so stored data stays valid. The import is add-only across revisions: it writes the new versions and never rewrites, deletes or unpublishes what an earlier revision wrote. The folder import (spec 235) publishes the newest `{n}.{R}.0` of each definition under its add-only rules; an older Elsa 3 version of a reusable whose `{m}.{R}.0` is below a newer version already published is refused by the activity version bump rule and skipped.

### `IReusableActivityImportCommand`

- **Kind:** atomic persistence command.
- **Purpose:** commits one selected dependency closure across Activity Design and Workflow Design.
- **Default implementation:** `EfReusableActivityImportCommand`, registered by `Elsa3ImportActivitiesEntityFrameworkCoreFeature`.
- **Opt-in EF Core implementation:** `EfReusableActivityImportCommand`, registered by `Elsa3ImportActivitiesEntityFrameworkCoreFeature`.
  It enlists the import ledger, Activities Design, and Workflows Design contexts in one `EfSharedTransaction`
  and writes through those lanes' own commands and atomic writers, so all three must name the same database;
  a split target is refused before any write.
- **Invariant:** all candidate documents and the durable receipt are preflighted before one cross-kind commit; identical reapply is an `AlreadyImported` no-op. It writes no catalog version for an imported reusable activity: a new definition gets its authoring state with no head and the draft of its first selected version, and the publish phase publishes the versions (spec 246).
- **Ownership boundary:** imported Activity/Workflow Definitions, immutable versions, and their
  provenance bindings are tenant-owned Design resources. User identity never participates in a
  provenance binding, so another user in the same tenant reuses exact imported resources.
- **Composition:** the generic `Elsa3ImportActivitiesFeature` depends only on mapping and contracts.
  A host selects `Elsa3ImportActivitiesEntityFrameworkCoreFeature` or `Elsa3ImportActivitiesEntityFrameworkCoreFeature`
  explicitly. Both register through `Elsa3ImportPersistenceBackend`: a repeat is idempotent, either order
  switches cleanly, and a custom store or command is refused rather than silently replaced.

### `IReusableActivityImportOperationStore`

- **Kind:** scoped durable operation store.
- **Purpose:** stores immutable expiring collection handles, deletes them, and reads completed apply receipts.
- **Default implementation:** `EfReusableActivityImportOperationStore`; opt-in EF Core
  implementation `EfReusableActivityImportOperationStore`.
- **Invariant:** a stored row is never rewritten: receipts are append-only and a collection upload is deleted,
  never updated. Reads are bound to the exact ambient tenant plus user scope; authorization mismatches are
  indistinguishable from absence.
- **Deletes:** a collection upload is deleted rather than kept.
  `DeleteCollectionAsync` removes one upload in its exact tenant-plus-user scope; `DeleteExpiredCollectionsAsync`
  removes a bounded batch of the ambient persistence scope's uploads, every user's, whose stored expiry has passed,
  oldest first. Both remove rows and decide nothing: when an upload is deleted is the operation service's rule (see
  "Upload retention" below). An implementation must delete the content, not mark the row.
- **Idempotency boundary:** the key namespace is the exact tenant-plus-user operation scope. The same
  textual key is independent for two users in one tenant, while each user can reconcile only their own receipt.

### `IReusableActivityImportPublisher`

- **Kind:** replacement contract (exactly one per shell), **no default** (spec 246 R-1).
- **Purpose:** publishes one imported reusable activity version from its draft through the host's regular publish
  path (preflight, then reviewed publish), under the plan's version id.
- **Implementation:** `PublisherReusableActivityImportPublisher`, registered by `Elsa3ImportActivitiesPublishingFeature`
  (`Elsa3.Activities.Design.Import.Publishing`), which also registers `ReusableActivityImportPublishPhase`.
- **Invariant:** a refusal is an outcome, never an exception; infrastructure failures propagate and the phase records
  them as `activity.publication.failed` for that version only. A `SchemaWriteRefusedException` is a refusal wherever it
  is raised: the publisher returns it as an outcome, and the phase records one from its own draft write or from a
  publisher that throws it, wrapped or not, as a refused state with the refusal's code, family and both versions
  (`ReusableActivityImportRefusals`, #5972). The engine-start folder import skips the version with its first error's
  message, so the family and versions reach the log; for a schema refusal or an unexpected failure it says the next
  start tries again instead of giving the upload remediation, and any other refusal keeps its remediation. A version
  blocked by a dependency names only that dependency, whose own skip says why.
- **Tenant:** the publisher must resolve the import's tenant.
- **Absence:** without an implementation, an apply that selects a reusable workflow is refused before anything is
  written with `ELS3-REUSABLE-PUBLISHING-UNAVAILABLE`.
- **Publish phase:** after the commit, `ReusableActivityImportPublishPhase` publishes the mutation's reusable versions
  in its order (dependencies first, ascending per definition), from deterministic drafts and with deterministic
  idempotency keys, and reports one `ReusableActivityPublicationState` per version on the receipt's `Publications`.
  `Publications` is never stored: a replay and a status read report it live from the publication store.
- **Reading a receipt:** a source's `activityVersionDisposition` describes the commit (`Created` = not yet published
  when the commit ran), not publication. Read `publications` to know whether a version is published; a version that is
  not carries a code and diagnostics whose remediation says what to change.

### `IReusableActivityCollectionAnalyzer`

- **Kind:** replaceable pure analysis strategy.
- **Default implementation:** `ReusableActivityCollectionAnalyzer`.
- **Output:** deterministic identities, exact rewrites, start-trigger facts, dispatch-to-activity refusals, missing/unsupported diagnostics, and complete cycle paths.
- **Uses:** `IReusableActivityTriggerClassifier` when registered.

## Authorized HTTP contract

`Elsa3ImportActivitiesFeature` exposes these permission-guarded routes:

- `POST migration/elsa3/reusable-activities/collections` — upload a raw authored-definition JSON array or a multipart selection of JSON and ZIP files as one collection. Each JSON document can contain a single definition or an array. The repeatable query parameter `alsoAsWorkflow` names, by definition id, a reusable workflow that also imports as a workflow.
- `GET .../collections/{collectionHandle}/analysis` — deterministic, side-effect-free, offset-paged analysis.
- `POST .../collections/{collectionHandle}/selection` — authoritative dependency-closure expansion and readiness.
- `POST .../collections/{collectionHandle}/apply` — exact Plan ID, selection, tenant-plus-user
  operation scope, and user-scoped idempotency binding; resulting Design resources remain tenant-owned. It needs
  `elsa3-import:manage` and `workflows/publishing:manage`, because it publishes the imported reusable activities.
- `GET .../imports/{idempotencyKey}` — durable lost-response reconciliation.

The default `ReusableActivityImportOperationService` implements `IReusableActivityExportFileUpload`.
Hosts that replace `IReusableActivityImportOperationService` can implement that optional interface on
the same instance to accept multipart uploads. A raw-only service returns HTTP 415 with
`elsa3.import.raw-collection-only` before reading the files. Studio can then submit a single JSON
file to that service using its original JSON-array contract.

A selection allows 16 MiB of uploaded file data, 32 MiB of expanded JSON, 2,000 ZIP entries
and 20,000 source versions by default. Collections expire after 24 hours and analysis pages contain at most 500 rows. Hosts may lower or raise these finite bounds through `ReusableActivityImportOptions`.
Apply never falls back to `ExecuteWorkflow`; recursive reusable composition remains a blocking
diagnostic with a complete typed cycle.

**Upload retention (#2330).** An upload is stored verbatim, every property of every activity included, so it can hold
literal credentials (an `Authorization` header value on an Elsa 3 HTTP request activity, for example). It is
review-session state: it lives until its apply is decided or its lifetime runs out, whichever comes first, and is then
deleted from the import ledger. `ReusableActivityImportOperationService` owns that rule:

- **A completed apply consumes the upload.** The collection row is deleted once the commit returns its receipt. The
  receipt is self-contained, so a replay of the same idempotency key and `GET .../imports/{idempotencyKey}` still
  answer; the replay repeats the delete, which covers an apply that committed and stopped before its delete ran. After
  an apply, analysis, selection and a second apply against that handle answer 404: importing a further subset of the
  same export needs a new upload.
- **A refused apply deletes the upload, unless its caller can continue with the same upload.** The outcomes that keep
  it are a stale plan or an invalid or non-closed selection (422), an idempotency conflict raised inside the commit
  (409: a concurrent request won the same key with other content, and if it applied another upload this one is still
  usable under a new key), an identity collision (409), a persistence failure (which includes a
  commit whose outcome is unknown, where the repeat needs the collection again), a schema write refusal and a
  cancellation. Every other outcome refuses the upload's content and deletes it; unknown outcomes fall
  on the deleting side on purpose. A malformed request (a blank plan ID or idempotency key) is refused before the
  upload is read and leaves it alone.
- **An expired upload is deleted, not only refused.** The read that finds an upload past its expiry deletes it and
  answers 410; later reads of that handle answer 404.
- **A recurring sweep deletes the expired uploads nobody reads again.** `ExpiredImportCollectionSweepTask` is an
  `IRecurringTask`, which is why this feature depends on `Tasks`. Every
  `ReusableActivityImportOptions.ExpiredCollectionSweepInterval` (15 minutes by default) it visits each persistence
  scope the host supplies (`IPersistenceScopeRunner`) and deletes at most `ExpiredCollectionSweepBatchSize` (100)
  expired uploads in each. Every node runs it; the delete is idempotent. It leaves a row at a schema version this
  build does not read (ADR 0077): such a row was written by a newer build and is left to a build that reads it. It does not
  visit the global partition, which no host-supplied scope names: an upload stored under a global persistence
  context is deleted by its apply or by the read that finds it expired.

The outcome is decided when these deletes run, so they do not observe the caller's cancellation: a client that
disconnects after a refusal does not leave the refused upload behind. A delete that fails leaves the outcome the caller
asked for in place (the receipt, the refusal, the 410) and is logged. The row then stays, and until its expiry it is
still readable and can still be applied, so a refused upload whose delete failed keeps its content at rest until
something deletes it: after a completed apply, a replay of the idempotency key repeats the delete; any later read of
the handle that finds it expired deletes it; and in a tenant partition, the sweep deletes it once its lifetime runs
out. So the one row nothing retries is a refused or expired upload in the global partition whose handle is never used
again. This paragraph is the one statement of that behavior; the code's documentation points here.

Between its upload and its apply or expiry the document is at rest in the ledger, as a reviewed import needs it to be.
The rule bounds that time; it does not encrypt the column, and it does not reach database backups.

**Credential literals (spec 188, FR-008).** Before the commit, apply judges every activity node the commit would store
through the credential-literal rule, `ICredentialLiteralValidator`, registered by `WorkflowDesignValidations`, on which
`Elsa3ImportJsonActivities` depends: the nodes of each imported workflow version's state and of each reusable
activity's `Body` (from which the materializer builds that activity version's descriptor payload), the root and every
node nested under it. The conversion refuses nesting deeper than the stored state can hold (`ELS3-ACTIVITY-NESTING-TOO-DEEP`,
422 `elsa3.import.validation-failed`): the stored workflow state and a reusable activity's descriptor payload keep the default JSON nesting limit of 64,
and each container adds the levels its native payload needs (14 Sequence containers, fewer Parallel or Switch ones). A
binding value that is itself deeply nested can still exceed that limit, and the apply then fails with a 500 before
anything is committed. The mapping nests children in the native structure of each container's Elsa 4 activity;
`Elsa3ImportedActivityNodes.Walk` (`Models`) reads every nested node back from any native payload without a structure
handler, and the importer judges each node on its own, its structure detached, so a host that registers the native
handlers does not judge a nested node twice. The apply is all or nothing, so a
literal, object, value read, expression or malformed secret reference on an input the installed activity declares a
credential refuses the whole apply and no workflow or activity is committed: one `CredentialLiteralRefusedException`,
answered 400 (`elsa3.import.request-invalid`) with the messages of every refused binding in `detail`. Each message names
the rule, the node, the input and the Elsa 3 workflow it was found in (`CredentialLiteralFinding.Located`), never the
value. The mapping stores each input binding under the declared input's reference key, whatever casing the Elsa 3
property name has, which is the key the rule matches; two properties that bind one input, or a property that matches
several declared inputs only ignoring case, refuse the apply with 422 (`elsa3.import.validation-failed`). A property that names no declared input or
output is not mapped. As at every entry point, a node whose activity the catalog does not hold is not judged;
publication refuses a version holding one. The rule does not apply to the upload itself; a refused apply deletes it,
and until the apply is decided it rests in the ledger. A delete that fails leaves it longer, as Upload retention above
states (Known gaps in the [credential-literal rule](https://github.com/elsa-workflows/elsa-foundation/blob/3fc2d87d42f7e51fb6a40467a586e81ef2494c2c/specs/188-workflow-secret-safety/contracts/credential-literal-rule.md)).

### `IActivityCollectionJsonSource` *(Feature contract — `Elsa3.Activities.Design.Import`)*
- **Kind:** Source (opens a stream of activity JSON — pull pattern).
- **Contract defined in:** `Elsa3.Activities.Design.Import` (this feature project). Implementing it requires a reference to this feature.
- **Signature:** `Task<Stream> OpenStream(CancellationToken cancellationToken);`
- **Register:** `services.AddScoped<IActivityCollectionJsonSource, MySource>()`.
- **Consumed by:** the import startup task (this feature), which reads each source's JSON stream and feeds the parsed activity definitions into the Activities.Design reconciliation pipeline.
- **Purpose:** plug in a new source of Elsa3-format activity JSON (e.g. embedded resource, remote URL, filesystem path).

**Known implementations (shipped):**
- None currently in-repo. Implement to point the importer at your Elsa3 activity definition file.

---

## Cross-references

- Activity catalog reconciliation that consumes the imported data: [`Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md`](../../../../../../Activities/src/Design/Reconciliation/Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md).
- Repo-wide index: [`EXTENSION_POINTS.md`](../../../../../../../EXTENSION_POINTS.md).
- Constitutional basis: §2.6.1 + §2.22.1.

## Draft-first collection Apply

Studio posts the reviewed collection to `collections/{collectionHandle}/apply-drafts`. The published activity choice is bound to its idempotency key. The existing `apply` operation keeps its original request type and publication behavior. Publication choices belong to `apply-drafts`. Both routes require import and publication management permission. A composed activity publisher is required for reusable selections so deferred publication can resolve reserved identities.

Custom operation services implement `IReusableActivityDraftImport` to offer draft Apply. The commit command must implement `IReusableActivityDraftImportCommand` and write current workflow drafts, reusable drafts and their reservations atomically. The operation store implements `IImportedActivityDraftReservations` for tenant-scoped lookup of the reserved version ID and SemVer. Missing draft support returns HTTP 501 before mutation.
