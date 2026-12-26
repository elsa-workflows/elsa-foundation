---
status: proposed
date: 2026-12-26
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
- **Recommendation:** change the rule. `SourceKind` and `SourceId` already say who provisioned a version, and
  `CreatedAt` says when. New columns would repeat them.

### §E2.8: built-in intrinsics

- **Rule:** the picker queries the catalog store, never live providers.
- **Code:** the engine's five intrinsics (Finish, Set Variable, Set Output, Set Correlation ID, Set Instance Name)
  come from `IntrinsicAuthoringDescriptorProvider`. They have no catalog row, and the availability policy cannot hide
  them.
- **Recommendation:** change the rule to name this one exception. Intrinsics are compiled into the engine, have no
  source to reconcile from and always run. Seeding rows for them would add a reconciliation path that can only agree
  with the code.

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
- **Recommendation:** change the rule, and delete `IDraftStateDiffEngine`, `DraftStateDiffEngine`, the 18 event types,
  their tests and their extension-point entries. They are public API that promises events no one sends. Removing them
  costs nothing before 4.0 and is a breaking change after it.

The 18 events are `ActivityAddedToDraft`, `ActivityRemovedFromDraft`, `ActivityMovedInDraft`,
`ActivityInputAddedToDraft`, `ActivityInputUpdatedInDraft`, `ActivityInputRemovedFromDraft`,
`ActivityOutputAddedToDraft`, `ActivityOutputUpdatedInDraft`, `ActivityOutputRemovedFromDraft`,
`VariableDeclaredInDraft`, `VariableUpdatedInDraft`, `VariableRemovedFromDraft`, `WorkflowInputAddedToDraft`,
`WorkflowInputUpdatedInDraft`, `WorkflowInputRemovedFromDraft`, `WorkflowOutputAddedToDraft`,
`WorkflowOutputUpdatedInDraft` and `WorkflowOutputRemovedFromDraft`. `DraftCreated`, `DraftDiscarded`,
`DraftValidating` and `DraftValidated` stay.

## Replacement text

On ratification these replace the current text, the constitution goes to **8.0.0** (rules are redefined and removed),
and the supporting detail in [elsa-worked-examples](../reference/elsa-worked-examples.md) drops its notes about the
difference.

**§E2.8, first paragraph:**

> Every activity the design-time picker can show, except the engine's built-in intrinsics, is a persisted
> `ActivityDefinition` row whose versions carry provenance (`SourceKind`, `SourceId`, `CreatedAt`). The picker MUST
> query the catalog store, never live providers or loaded assemblies; every source (CLR module, workflow, JSON file,
> script) reaches it through the catalog, and there is no `IsBrowsable` toggle. Intrinsics are code-owned, always
> addable and not subject to the availability policy. Context-aware filtering (tenant, role, feature flags, licensing)
> narrows the catalog's output and never creates entries.

**§E2.8, in the reconciliation paragraph,** replace the input `tier` clause with:

> present and the only content difference is input presentation (`tier`, display name, description) → rewrite `Hash`
> and `InputsSource` in place;

and add after the list of outcomes:

> Changed palette hints are also rewritten in place. No other stored content of a version changes.

**§E2.9.2,** replace `validation errors (`WorkflowDefinitionDraftValidation`)` with:

> validation errors (derived from the state, never persisted)

**§E2.9.7:**

> **§E2.9.7 Draft mutation:** one `IUpdateDraftCommand` takes the complete desired state with its layout beside it,
> and inside the per-draft lock assigns it, validates it and persists atomically. The last writer wins unless the
> request names the revision it read, which must then still be current. It publishes `DraftValidated`; it computes no
> per-change events. Lifecycle commands (`ICreateDraftCommand`, `ICloneDraftFromVersionCommand`,
> `IDiscardDraftCommand`, `IPromoteDraftToVersionCommand`) stay separate; a clone is a `DraftCreated` carrying
> `SourceVersionId`. Read-only commands use the named read ports. `DraftValidating` (Sequential, in the lock) and
> `DraftValidated` (Background) are unchanged.

## Consequences

- The three rules can be applied in review again.
- A consumer that later needs per-change history has to add it. It can compute the differences from the stored states
  it observes; the deleted engine stays in git history.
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
