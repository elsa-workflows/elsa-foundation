---
status: accepted
date: 2026-12-28
decision_context: Accepted on Sipke Schoorstra's authority alone; Joey Barten and Frans van Ek have not recorded agreement
amends: Elsa constitution §E2.8, §E2.9.2, §E2.9.7
---

# The constitution states the activity catalog and draft rules the code follows

## Context

Three Elsa constitution rules describe code that does not exist. A rule that the code breaks cannot be applied in
review, so either the rule or the code has to change.

## Decision

Change the three rules. Change no behaviour. The one code change is a deletion (the unpublished draft events).

### §E2.8: provenance

- **Rule:** every picker activity is a persisted `ActivityDefinition` row with `SourceKind`, `SourceId`,
  `ProvisionedAt` and `ProvisionedBy`.
- **Code:** `SourceKind` and `SourceId` are on `ActivityDefinitionVersion`. `CreatedAt` records when the row was
  written. `ProvisionedAt` and `ProvisionedBy` do not exist.
- **Recommendation:** change the rule. `SourceKind` and `SourceId` say which source a version came from, and
  `CreatedAt` says when. Neither says which person or service provisioned it. Nothing records that today, and the
  rule would stop asking for it.

### §E2.8: what the picker reads besides the catalog

- **Rule:** the picker queries the catalog store, never live providers or loaded assemblies.
- **Code:** two departures. The engine's five intrinsics (Finish, Set Variable, Set Output, Set Correlation ID, Set
  Instance Name) come from `IntrinsicAuthoringDescriptorProvider`: they have no catalog row, a fixed version `1` and
  no availability policy. It implements the public `IBuiltInAuthoringDescriptorProvider`, so any feature can add such
  entries. Catalog rows are also checked against the live `IActivityRegistry`, which hides or marks what the host
  cannot run and supplies the execution type, result type and providing feature.
- **Recommendation:** change the rule. Name intrinsics as the one source of uncatalogued entries, and allow the
  registry to describe or hide rows but not to add them. Intrinsics are compiled into the engine and have no source to
  reconcile from. Only the registry knows what this host can run. This narrows the provider interface, whose
  documentation lets any feature contribute built-ins.

### §E2.8: what reconciliation rewrites in place

- **Rule:** the one pre-GA exception to an immutable version is input `tier`, which rewrites `Hash` and
  `InputsSource`.
- **Code:** the rewrite also covers an input's display name and description. Changed palette hints
  (`elsa.activity-palette`) are rewritten too.
- **Recommendation:** change the rule, and make the exception permanent rather than pre-GA. None of these fields
  changes what a run does. Without the rewrite, correcting a label under an unchanged version number stops
  reconciliation with `ActivityVersionHashMismatchException`, which is as true after 4.0 as before.

### §E2.9.2: validation errors

- **Rule:** validation errors are out of scope for `WorkflowDefinitionState` and live in
  `WorkflowDefinitionDraftValidation`.
- **Code:** there is no such entity. Errors are derived by `DraftValidating` handlers and never persisted.
- **Recommendation:** change the rule. A stored copy of derived errors can go stale.

### §E2.9.7: draft mutation

- **Rule:** one diff-based `IUpdateDraftCommand` assigns the desired state last-writer-wins and publishes one event per
  detected difference.
- **Code:** the command assigns the full desired state, refuses it when `ExpectedRevision` is given and no longer
  matches, and publishes `DraftValidated`. It computes no difference. `DraftStateDiffEngine` and 18 mutation event
  types remain, unregistered, unpublished and without subscribers.
- **Recommendation:** change the rule, and delete the diff engine and the 18 events. They are public API that promises
  events no one sends. Removing them costs nothing before 4.0 and is a breaking change after it.
- **Also not covered by the rule:** `IAddWorkflowDefinitionCommand` creates a draft without validating or publishing,
  `ISubmitWorkflowDefinitionCommand` validates (publishing `DraftValidating`) but publishes no lifecycle event, and applying an activity upgrade rewrites or
  creates drafts directly, again without either. The replacement text states this as it is. Making all three validate
  and publish would be a code change, to be asked for separately if a subscriber must see every draft.

The 18 events are `ActivityAddedToDraft`, `ActivityRemovedFromDraft`, `ActivityMovedInDraft`,
`ActivityInputAddedToDraft`, `ActivityInputUpdatedInDraft`, `ActivityInputRemovedFromDraft`,
`ActivityOutputAddedToDraft`, `ActivityOutputUpdatedInDraft`, `ActivityOutputRemovedFromDraft`,
`VariableDeclaredInDraft`, `VariableUpdatedInDraft`, `VariableRemovedFromDraft`, `WorkflowInputAddedToDraft`,
`WorkflowInputUpdatedInDraft`, `WorkflowInputRemovedFromDraft`, `WorkflowOutputAddedToDraft`,
`WorkflowOutputUpdatedInDraft` and `WorkflowOutputRemovedFromDraft`. `DraftCreated`, `DraftDiscarded`,
`DraftValidating` and `DraftValidated` stay.

The deletion also covers:

- `IDraftStateDiffEngine` and its baseline line in the architecture guard `CoreImplementationShape`.
- Only the engine's tests. The command, registration, validation and event-naming tests in the same folders stay, as
  does the shared test kit without its engine helper.
- Their lines in the public API baselines under `eng/public-api`.
- The text that still describes per-change events: the extension-point catalogs (root, design API and validations),
  `IUpdateDraftCommand`, `UpdateDefinition`, `WorkflowDefinitionDraftLayout` and `docs/reference/framework-examples.md`.

## Replacement text

These replace the previous text in constitution **8.0.0** (rules are redefined and removed), and the same change
updates what repeats them: [elsa-worked-examples](../reference/elsa-worked-examples.md) (the
notes about the difference, the provenance fields, "pre-GA exception"), the
[review checklist](../contributing/review-checklist.md) (the picker gate and "one diff-based command"), the content and retention authority
entries in the [glossary](../glossary/elsa.md), and the reconciler's "Pre-GA" comment.

**§E2.8, first paragraph** (the closing detail link stays):

> Every activity the design-time picker can show is a persisted `ActivityDefinition` row whose versions carry
> provenance (`SourceKind`, `SourceId`, `CreatedAt`), except the engine's built-in intrinsics. The picker MUST query
> the catalog store and, apart from the intrinsics, never live providers or loaded assemblies; every source (CLR module, workflow, JSON file, script)
> reaches it through the catalog, and there is no `IsBrowsable` toggle. Intrinsics are code-owned, supplied by an
> `IBuiltInAuthoringDescriptorProvider`, always addable, outside the availability policy and not versioned by SemVer;
> nothing else may use that provider. The host's activity registry may hide or mark a row it cannot run and add runtime
> facts to it. Context-aware filtering (tenant, role, feature flags, licensing) narrows the catalog's output and never
> creates entries.

**§E2.8, in the reconciliation paragraph,** replace the input `tier` clause with:

> present and the only content difference is input presentation (`tier`, display name, description) → rewrite `Hash`
> and `InputsSource` in place;

replace `absent → create` with:

> absent → create, unless the definition is edited in Studio on this host or its publication is refused

and add after the list of outcomes:

> A skipped same-hash candidate or a presentation rewrite also refreshes changed palette hints in place. No other
> stored content of a version changes.

**§E2.9.2,** replace `validation errors (`WorkflowDefinitionDraftValidation`)` with:

> validation errors (derived from the state, never persisted)

**§E2.9.7:**

> **§E2.9.7 Draft mutation:** one `IUpdateDraftCommand` takes the complete desired state with its layout beside it,
> and inside the per-draft lock assigns it, validates it and persists atomically. The last writer wins unless the
> request names the revision it read, which must then still be current. It publishes `DraftValidated`; it computes no
> per-change events. Lifecycle commands (`ICreateDraftCommand`, `ICloneDraftFromVersionCommand`,
> `IDiscardDraftCommand`, `IPromoteDraftToVersionCommand`) stay separate; a clone is a `DraftCreated` carrying
> `SourceVersionId`. Adding or submitting a definition and applying an activity upgrade write drafts themselves and
> publish no draft lifecycle event. Read-only commands use the named read ports. `DraftValidating` (Sequential) is
> published wherever a draft is validated; `DraftValidated` (Background) follows a create, clone or update. Validation
> needs the host's inline event publisher and `DraftValidated` its deferred publisher.

## Consequences

- The three rules can be applied in review again.
- A consumer that later needs per-change history has to add it on the write path: drafts are overwritten in place and
  `DraftValidated` carries no previous state. The deleted engine stays in git history.
- §E2.8 and §E2.9 keep their draft and provisional markers. This decision does not ratify the rest of them.

## Alternatives considered

- **Change the code to match the rules.** Add the two provenance columns, seed catalog rows for intrinsics, limit the
  rewrite to `tier`, persist validation errors and publish the 18 events. Each adds state or work that nothing reads.
  Limiting the rewrite would also turn a label correction into a failed reconciliation.
- **Amend §E2.9.7 but keep the events as an unpublished contract** for later event sourcing. Keeps about twenty public
  types and their tests for a consumer that is not planned, and their shape would be fixed before that consumer
  states what it needs.
- **Keep the rewrite pre-GA only.** Then 4.0 needs a code change to remove it, and afterwards a source must publish a
  new version to fix a typo.
