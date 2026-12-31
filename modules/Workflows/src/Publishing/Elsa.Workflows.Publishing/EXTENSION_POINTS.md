# Extension points — Workflows Publishing engine

This is the authoritative catalog of supported replacements and contribution seams owned by the endpoint-free
**publish + compile engine** (`Elsa.Workflows.Publishing`). Contracts live in
`Elsa.Workflows.Publishing.Core`; the defaults and composition documented here live in this engine feature.
The transport surface (HTTP endpoints, API capabilities), transport authorization, and the activity-draft
publish/test-run seams are owned separately by the API feature —
see [the Publishing API catalog](../Api/EXTENSION_POINTS.md).

The authority and failure invariants are owned by
[ADR 0043](../../../../../docs/adr/0043-publication-slots-define-start-authority.md); shared terms remain in the
[Elsa glossary](../../../../../docs/glossary/elsa.md) and [root glossary](../../../../../docs/glossary/root.md).

Most contracts below are on the **override** axis: one implementation owns the responsibility. Executable
compilation enrichment is the documented **contributor** (fan-in) exception.

## Overridable contracts

| Contract | Built-in default | Replace when |
|---|---|---|
| `IActivityTemplateCompiler` *(Publishing Core)* | `ActivityTemplateCompiler` (scoped) | Candidate dependency resolution, provider compilation or template admission differs. |
| `IActivityTemplateInputBindingCompiler` *(Publishing Core)* | Scoped `RuntimeInputBindingCompiler` | A template provider needs the registered binding compiler to lower graph input reads, compile native intrinsic inputs under their declared policy, compile canonical native-container variables and pin assignment conversions from actual declared source types. |
| `IActivityPublicationCandidateEvaluator` *(Publishing Core)* | `ActivityPublicationCandidateEvaluator` (scoped) | One publication verdict combines validated candidate content, compiler diagnostics and selected capability readiness. |
| `IActivityPublicationReadiness` *(Publishing Core)* | `ActivityPublicationReadiness` (scoped) | Runtime/storage availability or its stable review fingerprint differs. |
| `IActivityCatalogProjection` *(Publishing Core)* | `ActivityCatalogProjection` (scoped) | Derived read-only activity descriptors/publication metadata need a different projection. |
| `IActivityDraftPublicationIdentity` *(Publishing API)* | Optional scoped reservation lookup | Binds reviewed publication of an imported draft to the ID and SemVer already referenced by its callers. |
| `IActivityPublicationVersionPolicy` *(Publishing Core)* | `ActivityPublicationVersions` (scoped) | Release choices differ while respecting the contract compatibility floor. |
| `IWorkflowExecutableCompiler` | `WorkflowExecutableCompiler` (scoped) | Compilation, artifact hashing, validation, or executable projection differs. |
| `IWorkflowActivationAuthority` *(Core — Elsa.Workflows.Runtime.Core)* | `InMemoryWorkflowActivationAuthority` (singleton) | Activation-slot authority and revision CAS must survive restart. Owned by Runtime, not Publishing. |
| `IPublicationRecordStore` | `InMemoryPublicationRecordStore` (singleton) | Publication lifecycle/audit history must survive restart. |
| `IPublicationPolicyStore` | `InMemoryPublicationPolicyStore` (singleton) | Host/workflow policy and revision CAS must survive restart. |
| `IActivityPublicationReceiptStore` | `InMemoryActivityPublicationReceiptStore` (singleton) | Activity publication outcomes and idempotency bindings must survive restart or be shared across nodes. |
| `IPublicationPolicyResolver` | `PublicationPolicyResolver` (singleton) | A host needs a different policy source while preserving explicit-request precedence and safe defaults. |
| `IPublicationPreflightService` | `PublicationPreflightService` (singleton) | A host adds claim constraints beyond provider cardinality. |
| `IPublicationActivator` | `PublicationActivator` (scoped) | Authority coordination uses another transactional boundary while preserving CAS and compensation invariants, and `CompleteAsync`'s journal convergence (see Activation below). |
| `IPublicationSlotUnpublisher` *(Publishing)* | `PublicationSlotUnpublisher` (scoped) | Normally called rather than replaced: a host takes a published workflow out of service from its own code. `UnpublishAsync(definitionId, slotName)` withdraws whatever is published; `UnpublishAtRevisionAsync(definitionId, slotName, expectedRevision)` refuses when the slot changed since the given revision. The unpublish endpoints and the deletion of a workflow use it. |
| `IPublicationSlotRestorer` *(Publishing)* | `PublicationSlotRestorer` (scoped) | Normally called rather than replaced: `RestoreAsync(definitionId, slotName)` puts a withdrawn workflow back into service. The restore endpoint uses it. |

Register replacements before the feature's `TryAdd` defaults, or use `services.Replace(...)`. Persistence
packages that replace a related store family should remove and register the whole family explicitly so a host
cannot accidentally split one authority model between process-local and durable state.

The EF Core composition (`Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore`) replaces the four authority
stores and `IActivityPublicationReceiptStore`. It must preserve one immutable request fingerprint per
tenant-owned idempotency key; receipt lookup must use the request authorization context's tenant scope and must
not depend on the continued existence of the source draft. An Applied receipt is written by
`ICommitActivityPublicationCommand<ExecutableActivityTemplate, WorkflowExecutableSourceReference,
ActivityPublicationReceipt>` in the same atomic transaction as the activity version, definition head, template,
Source Reference, layout, and dependencies. A persistence replacement must retain that shared transaction
boundary and recompute the canonical request fingerprint with `ActivityPublicationRequestFingerprint` before
accepting the receipt.

## Contract obligations

### Candidate publication services

These six contracts are replacements: exactly one implementation per shell. Register before the feature defaults or use `services.Replace(...)`; a startup task rejects missing or duplicate registrations, including a second registration added after defaults, before publication reconcilers run. They are not contribution collections.

The compiler request/result and `ActivityTemplateCandidate` models live in Publishing Core. Draft publication and provider-backed source publication share the evaluator, readiness and catalog projection; draft publication also consumes the release policy. Typed domain source adapters can consume these Core ports without referencing this engine implementation. A provider-backed source publisher may supply an evaluator without the default template compiler.

The evaluator must preserve the validator's refusal even without an error diagnostic, return ordered diagnostics against the candidate's actual subject, and admit only successful compilation with no error diagnostics. The compiler retains exact dependency pins and provider/template admission policy. Its input binding compiler must preserve declared input types, reference keys and explicit expression parameter bindings when lowering template nodes. Readiness reports the selected Runtime consumers/schema versions and durable storage drivers, and binds review to a stable fingerprint. Catalog projection derives activity ports, emitted outcomes and immutable publication metadata from the validated contract and compiled template; it does not create editable source. Release choices must satisfy the existing semantic-version compatibility floor; recommendation and activation remain separate domain commands. Replacements must preserve those obligations and each owning publisher's canonical commit and authorization boundaries.

### Authority stores

- `IPublicationSlotStore` no longer exists. The definition-keyed ledger is `IWorkflowActivationAuthority` in
  `Elsa.Workflows.Runtime.Core`, with revisioned `TryActivateAsync` / `TryDeactivateAsync` transitions and an
  explicit `WorkflowActivationSource` ownership field. A failed expected revision must leave the slot unchanged.
  There is one ledger per engine, so the publish pipeline and artifact importer cannot double-activate a
  definition. Publishing requests activation through `IWorkflowActivationCoordinator` and retains only its
  publication record attempt journal; that journal never decides serving.
- `IPublicationRecordStore` retains publication lifecycle and failure facts and supports conditional status
  transitions. `FindByIdsAsync(publicationIds)` resolves exact publication identities in a bounded batch;
  providers without this lookup may return no records, leaving the published source version unavailable.
  Override `ListByDefinitionIdsAsync(definitionIds)` and set `SupportsDefinitionIdLookup` to true only when
  the provider can completely resolve a bounded definition set without scanning the journal. The default
  capability is false: absent records cannot establish Draft instead of Retired. In-memory storage supports
  it; EF does not. See the [Design lookup contract](../../Design/Api/EXTENSION_POINTS.md#iworkflowdefinitionpublicationstatelookup-contract--elsaworkflowsdesignpersistencecore)
  for how these facts enrich definition views.
- `IPublicationPolicyStore` stores the host policy under a null workflow ID and optional workflow overrides;
  writes are revision-checked. `FindByDefinitionIdsAsync(definitionIds)` resolves workflow overrides in a
  bounded batch when `SupportsBatchDefinitionLookup` is true; otherwise readers treat the configured primary
  slot as unknown. In-memory and EF providers support this capability.

The supplied EF Core provider implements both stores. Compose
`services.AddPublishingEntityFrameworkCore(...)`; its tables, indexes, CAS behavior, and serializers are
provider-neutral with respect to this engine feature.

### Policy and preflight

`IPublicationPolicyResolver` must preserve the precedence and explicit coexistence rules in ADR 0043. It returns
the resolved action, slot, policy source, and revision used by management clients.

`IPublicationPreflightService` compares candidate claims with authoritative claim sets. Replacements may add
host constraints, but must not weaken provider-declared `Exclusive` cardinality or treat shared definition or
artifact identity as an authority exemption. Trigger extraction/cardinality belongs to Runtime's contracts.

### Activation

`IPublicationActivator` coordinates prepared candidates, slot CAS, record lifecycle, old-authority preservation,
and compensation. A losing or failed candidate cannot make the old publication invisible.

The publish, restore and unpublish handlers hold the lock `WorkflowDesignPersistenceLockKeys.DefinitionKey`, and so does the
permanent deletion of a definition or a version. A publish and a restore refuse a version that is gone and a workflow in the
recycle bin, and a permanent deletion refuses what is published, so a workflow doesn't end up serving without its definition.
Moving a workflow to the recycle bin commits without that lock and then takes it to unpublish. A publish that was already
running is so undone, and a later one is refused. Shell start unpublishes deleted workflows that are still in service: a source
reconciler deleted them, or the process stopped in between. Code that activates a stored definition in another way takes the same lock and makes the same
check. When the lock is lost with its database connection, the work stops where it can; a commit that is
under way at that moment can still land.

A publish that stops before the runtime's switch leaves a `Candidate`. The next activation of the slot records it as `Failed`
with `publication_interrupted`: it expects an older revision than the slot then has, so it can never serve. One that did
serve, by the reference it left, is recorded as `Retired`.

Publishing has no projection seam of its own. `PublicationActivator` hands each candidate to Runtime's
`IWorkflowActivationCoordinator`, which moves the slot, its serving projections and the replaced publication's source
reference in one commit; `IWorkflowActivationSwitch` in the
[Runtime Core](../../../../../engine/src/Runtime/Core/Contracts/IWorkflowActivationSwitch.cs) defines what that commit guarantees
([#2230](https://github.com/elsa-workflows/elsa-foundation/issues/2230)). Unpublish turns off the activation that
serves the slot, and retires the
slot's publication record and every other `Active` record of the slot from the status it is in, a `Candidate` included. Derived
projection notifications occur only after the durable serving set reaches its final state: the coordinator then tells
every `IWorkflowTriggerIndexObserver`, such as the workflow library's.

The publication journal follows the slot the same way
([elsa-workflows/elsa-foundation#2223](https://github.com/elsa-workflows/elsa-foundation/issues/2223)). The
runtime's switch commits before the journal is written, so a process that dies in between leaves the slot's publication
serving but a `Candidate`, and the one it replaced `Active` with its source reference retired.
`IPublicationActivator.CompleteAsync(definition, slot)` first has the coordinator make sure the slot's activation serves
(`IWorkflowActivationCoordinator.EnsureServingAsync`, which fails for a slot whose activation's projection is missing,
replaced or not switched on, which only a fault or a manual change leaves, and reports how to clear it, which for a slot Publishing owns is to unpublish, then publish again). Once the publication serves (the slot still names it at the revision completion read, and its source reference is
live), it retires every other `Active` publication of the slot whose source reference the runtime has retired, then
marks the slot's publication `Active` with an activation time; a `Retired` publication the slot names again, after a
failed replacement handed the slot back, is marked `Active` the same way, and retired again if the slot has moved
on by the time it is marked. Marking the slot's publication active is the
last write, here and in `ActivateAsync`, so a process that stops part way leaves it lagging for the next completion.
Every write is a status compare-and-swap, so completions are idempotent and concurrent ones apply each transition
once. The journal is left alone when completion fails or when the slot is empty or owned by another source, and the
slot's publication is left alone when it has failed or its reference is retired: none of those serves. It runs:

- before every `ActivateAsync`, so a replacement retires the publication it replaced from `Active`;
- in `PublishWorkflowRequestHandler` when a same-version republish finds the slot's publication not yet `Active`. The
  republish answers once it is; one that cannot be completed is refused with the completion's failure code (HTTP 409),
  never reported as published;
- at shell start, in `CompleteInterruptedPublicationsStartupTask` (`[Order(5)]`, every node), for every occupied slot
  publishing owns (the `OccupiedActivationSlots` service), so a designer-published workflow heals without another
  publish.

`ActivateAsync` never journals a second active record for an activation it did not mint. The coordinator answers
`AlreadyActive` without minting anything when the slot already serves the candidate's version unchanged, which a same-version
publish that lost a race, or that preflighted before the winner moved the slot, reaches. When the slot names the
candidate itself (a retry of an interrupted publish) the candidate is marked `Active` as usual. When it names another
publication, the candidate is recorded `Failed` with `artifact_already_serving` and the result is a success carrying the
publication the slot names, once completion has brought that record to `Active`: the same answer a same-version republish
gets from the handler's early return (`WasCreated` false), and what the caller asked for, since the artifact serves. When
that record cannot be confirmed active, or another source owns the slot (`slot_owner_conflict`), the candidate is failed
and the result is a failure. Implementers of `IPublicationActivator` keep this: a successful result's `Publication` may
therefore be a record other than the candidate, and the publish handler reads the view from it.

## Persistence-provider checklist

A Publishing persistence package that backs the engine's authority state should:

1. Implement the two Publishing-owned authority stores (`IPublicationRecordStore`,
   `IPublicationPolicyStore`) plus `IActivityPublicationReceiptStore` and register them as one composition unit. Activation is not among them: it is `IWorkflowActivationAuthority`,
   backed by the Runtime EF Core store family, and a Publishing persistence package must neither implement
   nor register it.
2. Compose Runtime persistence that enforces unique activation-slot identity and compare-and-swap revisions
   in storage, not only in process memory; do not recreate that authority inside Publishing.
3. Index publication records by slot.
4. Version wire documents and provide upcasters/fixtures for every prior version.
5. Prove restart behavior, stale-revision rejection, and compensation with provider tests.
6. Keep Runtime executable/reference/trigger/schedule stores in their owning Runtime persistence module; do not
   move those contracts into Publishing merely because the publish flow consumes them.
7. Persist activity publication receipts by opaque hashed operation identity and prove same-request replay,
   different-request rejection, stale-review no-write, and receipt rollback with every other publication
   document.

The supplied EF Core provider (`AddPublishingEntityFrameworkCore(...)`) composes these together with the API
feature's `IActivityDraftTestRunStore`.

That EF composition also registers `RebuildActivityUsageStartupTask` (`IStartupTask`, scoped,
`[Order(6)]`). After catalog reconciliation it works in a separate, explicitly privileged scope across
tenants. Each shell start rebuilds the derived usage snapshot from current activity and workflow
drafts and versions, serialized by a per-shell distributed maintenance lock. Lock and rebuild failures
are logged without failing shell activation; shutdown cancellation propagates and lock loss cancels the rebuild.
A failed rebuild preserves the previous snapshot. With no snapshot, the dependency API returns
`503 activity.dependency.unavailable` with recovery guidance, rather than claiming zero usages.

It also registers `IActivityUsageRefresher` (scoped), which Activities Design calls before it reads usages and before
it plans an upgrade. A refresh reads only the drafts and versions that changed since the last one, so saving a workflow
costs nothing extra. A draft that can't be read keeps the usages it had, and is logged.

## Executable compilation fan-in

### `IExecutableCompilationSource`

- **Kind:** Source. Each implementation asynchronously returns one immutable `ExecutableCompilationContribution`
  from `GetContributionAsync(ExecutableCompilationContext, CancellationToken)` without mutating the compiled tree.
- **Context:** The source sees the resolved compile source, compiled root, request, and explicit optional tenant
  scope. It may return deterministic node-metadata claims and exact child artifact/node dependency claims.
- **Composition:** `ExecutableNodeMetadataEnricher` publishes the named Sequential `ExecutableCompilationCollecting`
  inline event. This engine owns the single active `CollectExecutableCompilation` handler, which resolves sources
  in stable type-identity order, stamps source ownership, validates the complete claim set, and appends it to the
  event for read-back.
- **Conflict rule:** Equal metadata or dependency duplicates are idempotent. Unequal node metadata, multiple child
  identities for one node, or multiple hashes for one child artifact fail with deterministically ordered owner
  identities. Unknown nodes, blank claims, null results, and unstamped contributions are rejected before the event
  result is exposed.
- **Known implementation:** `WorkflowReferencePinSource` *(this engine)* pins the published workflow that a literal
  input marked `WorkflowReference` names, as node metadata and an exact dependency claim, after checking tenant and
  liveness.
- **Known implementation:** `DispatchInputsCheck` *(cross-domain — DispatchWorkflow Design)* checks literal child inputs
  against the named workflow's input contract. It contributes no claims.
- **Known implementation:** `DecisionPinSource` *(cross-domain — `Elsa.Decisions.Workflows`)* resolves a permitted published decision once and contributes its exact frozen artifact/profile/semantics metadata. Decision identity is not a child workflow-executable dependency claim.
- **Boundary:** Collection occurs after node compilation and before executable hashing. The compiler canonicalizes
  declared workflow inputs and exact direct dependencies into behavioral identity, then validates every reachable
  child graph by full artifact ID/hash before publication can activate the candidate.

## Design-time side-effect profile

### `IActivitySideEffectProfileReader` *(Core — `Elsa.Workflows.Runtime.Core`, spec 261 FR-513)*

- **Kind:** Replacement contract with one implementation, `ActivitySideEffectProfileReader`, registered by
  `WorkflowsPublishingFeature` (`TryAddScoped`).
- **Usage:** `ReadAsync(activityVersionId)` returns the `SideEffectProfile` the executable compiler would pin for an
  activity version: a registered activity's `[ActivitySideEffectProfile]` (`External` when unmarked) and `External` for
  any other consumer, such as a reusable graph activity; null when the version does not exist.
- **Consumer:** `CompensationReplaySafeValidator` *(cross-domain — Activities.Compensation)*, which treats a missing
  reader as "no warning".

## Activity-template provider contributors

| Contract | Kind and registration | Consumer | Known implementation |
|---|---|---|---|
| `IActivityTemplateProviderCompiler` | Contributor keyed by stable provider identity and manifest schema. Provider features register implementations; `IActivityTemplateProviderCompilerRegistry` rejects ambiguous ownership. | `ActivityTemplateCompiler` performs deterministic provider compilation before executable hashing. | `GraphActivityProvider` *(cross-domain — Activities Graph Design)*; `AgentTemplateCompiler` *(cross-domain — Agent Design)* |
| `IActivityTemplateDependencyDiscoverer` | Contributor keyed by stable provider identity and manifest schema. Provider features register implementations; `IActivityTemplateDependencyDiscovererRegistry` resolves the exact discoverer. | `ActivityTemplateCompiler` discovers exact direct dependencies before compilation. | `GraphActivityProvider` *(cross-domain — Activities Graph Design)*; `AgentDependencyDiscoverer` *(cross-domain — Agent Design)* |

The Activity Graph implementation and its feature registration are documented in the
[contributing-feature catalog](../../../../Activities/src/Graph/Design/EXTENSION_POINTS.md).

The provider/compiler/discovery registries are scoped. Contributors that read selected persistence
access or scoped model metadata must remain in the publication operation; stateless singleton
contributors remain supported. The agent registrations are documented in their
[contributing-feature catalog](../../../../Agent/src/Design/EXTENSION_POINTS.md).

## Cross-domain seams consumed by the engine

- Runtime executable artifacts, source references, trigger extraction, projection observers, and
  recurring schedules: [Runtime publication registration](../../../../../engine/src/Runtime/Publications/Extensions/WorkflowPublicationDefaults.cs).
- Design version and layout reads used by compilation: [Workflows Design extension points](../../Design/Api/EXTENSION_POINTS.md).
- Design reconciliation completion (`WorkflowVersionsReconciled`), subscribed by the engine's
  `PublishReconciledWorkflowVersions` for publish-on-reconcile (spec 147):
  [Workflows Design Reconciliation extension points](../../Design/Reconciliation/Elsa.Workflows.Design.Reconciliation/EXTENSION_POINTS.md).

## References

- Engine behavior and composition: [README](README.md).
- Transport surface, transport authorization, and activity-draft seams: [Publishing API catalog](../Api/EXTENSION_POINTS.md).
- Publication authority decision: [ADR 0043](../../../../../docs/adr/0043-publication-slots-define-start-authority.md).
- Repo-wide index: [root extension-point index](../../../../../EXTENSION_POINTS.md).

### Structure-owned occurrence inputs

`ActivityTemplateOccurrenceCompilation.StructureInputs` optionally carries the owning Design handler's input projection from a graph provider to the publishing coordinator. Providers emit effective ordinary/projected argument states and validate their references against that same view. `ActivityTemplateCompiler` lowers declarations/policies against the exact source template into optional `ExecutableActivityTemplateOccurrenceOverlay.InputContracts`; no Design types enter Runtime artifacts. Placement compiles and stamps these same contracts, then applies the existing closed-scope variable/result remapping. Null is omitted for ordinary occurrences, preserving their serialized shape and template hashes. Switch condition overlays also retain their authored case outcomes on the placed contract.

## Material-neutral publication lifecycle

`IPublicationActivator.ActivateMaterialAsync(PublicationMaterialActivationRequest, CancellationToken)` is an opt-in replacement member in Publishing Core. Its default refuses before effects; a native-only implementation never receives a fabricated native workflow. `PublicationActivator` forwards exact stored native/model material and its logical source to Runtime Core's `IWorkflowActivationCoordinator.ActivateMaterialAsync`, retaining the ordinary candidate journal, serving-slot switch, compensation and completion reconciliation. Runtime independently validates physical material and publication authority.

The ordinary unpublish/restore handlers use the same logical slot and exact retained model provenance. Restore allocates a new activation reference rather than reviving a retired reference. A same-artifact no-op returns the actual serving publication and fails the unused candidate. This bridge does not add a model compiler or establish genuine BPMN input/queue, process/restart or full standalone-trigger acceptance.
