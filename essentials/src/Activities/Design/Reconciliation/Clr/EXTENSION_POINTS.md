# Extension points — Activities.Design.Reconciliation.Clr

A reconciliation **source** module (§2.6.1). It contributes to the activity catalog reconciliation
lifecycle anchored at `Elsa.Activities.Design.Reconciliation`; it owns no catalog of its own.

---

## Contributions to other domains

### `IActivityReconciliationSource` *(Core contract — `Elsa.Activities.Design.Core`)*
- **Implementation:** `ClrActivityReconciliationSource` (`SourceKind => "CLR"`).
- **What it does:** returns one `ActivityVersionReconciliationModel` per activity installed in the shell's `IActivityRegistry`.
- **Register:** `services.AddScoped<IActivityReconciliationSource, ClrActivityReconciliationSource>()`
  (done by `ClrActivityReconciliationFeature`).
- **Consumed by:** `CollectActivityVersions` in `Elsa.Activities.Design.Reconciliation`,
  which injects every `IActivityReconciliationSource` and reconciles the returned versions.
- **Stable identity:** provider and consumer key `elsa.activity-registry`, schema `1`; the payload is the serialized `ActivityDescriptor`.
- **Publication bridge:** when the Publishing API feature is present, its single
  `IActivitySourceVersionPublisher` commits the source-owned catalog and immutable runtime artifacts as
  one persistence operation. Reconciliation remains usable without Publishing for isolated catalog tests.
  Nodes reconciling the same source converge (#2189). When another node publishes the version first, the
  commit finds it already published (`ActivityVersionAlreadyPublishedException`), and it counts as published
  if the stored publication is identical. Identical means every persisted member is equal apart from the
  clock fields, row number and lifecycle status; the code lists them once, in
  `SourceOwnedActivityVersionPublisher.MembersNotCompared`. A commit that loses a concurrency or uniqueness
  race does not take that as the version being published: the activity management projection's checkpoint
  sequence is global, so the winner may be another node publishing a different activity. The EF commit runs
  again with fresh reads, up to three attempts, and reports the version published only if a read finds it.
  A commit that loses every attempt fails the pass with the lost race, an `InvalidOperationException`, as
  does any other commit failure. CLR content has no provider compiler, so it keeps the single-node source-owned
  root; provider-backed content is compiled and refused per version instead (see the reconciliation catalog).
- **Catalog:** [`Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md`](../Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md).

---

## Serialized-shape contribution

### Serialized read shapes

- **Kind:** Enumerable contributor (`IActivitySerializedShapeSource`); multiple matching owners are refused.

`IActivitySerializedShapeSource` (`Elsa.Activities.Design.Core`) contributes immutable outgoing shape
facts for an already admitted source contract. The CLR feature registers one scoped contribution.
The source matches the configured CLR source identity and exact catalog version/projection, including
typed whole `$result` when no named Output rows exist. Boundary and scoped-value types use the actual
activated `IVariableTypeDescriptorCatalog` and the host's resolved `IActivityContractCapabilityCatalog`;
an authored alias never opens arbitrary CLR types or the runtime alias registry.

Type admission alone does not establish the actual serialized profile of a Workflow input, variable or
current item. For an admitted type whose members the metadata reader can read, and for a List, Array, HashSet
or Dictionary of one, the CLR contribution returns `Declared` with `activity.shape.declared-type`: the type's
members under the activity-value profile (on the collection's `Element` or the map's `MapValue`), as advisory
names for authoring help. A member path below a collection keeps the unbound answer. Validation and the Activity Data picker
treat `Declared` as Unknown. Every other case returns Unknown with
`activity.shape.serialization-profile-unbound`: an admitted whole type can be retained, but a nonempty
literal path has no asserted selected type. Request seeding preserves caller JSON or default
System.Text.Json keys; expression and activity writers also differ. No value is normalized or
case-folded. Those sources retain literal reads with deferred fit; an actual owner with authoritative
schema/profile facts can contribute the same port later.

The feature supplies the same pure default type-capability projection as the API with `TryAdd` for
endpoint-free hosts. A host replacement wins, and API and headless consumers resolve the same configured
catalog instance. The base Expressions feature supplies selectable type contracts; no expression
language is required. The new implementation reference is to Expressions Core only.

Admitted activity-result queries read metadata only. They retain literal serialized member names, outgoing nullability ReadState,
conditional member omission and collection kind, with one global returned-member budget and bounded
depth. A member-path subtree retains conservative nullable/optional prefix facts. Converters,
including a type-level converter on `Nullable<T>`'s underlying type, polymorphism, extension data,
unsupported inclusion/platform codecs and unavailable assets remain unknown or unavailable. A
nullable enum without a type-level converter stays a Known scalar. No DTO, getter, attribute or converter is constructed or invoked.

Profile, admitted source contract and consulted metadata assets have separate revisions. They do not
change existing catalog fields or hashes. Resource/disclosure authorization and selection of exactly
one matching contribution belong to the scoped analysis owner; these facts do not grant write access.
After exact source/version/metadata checks, `activity.shape.no-typed-result` means no atomic typed result
exists. Asset/schema/profile failures remain uncertainty, with final publication admission owned by the compiler.

---

## Options

- **`ClrReconciliationOptions.SourceId`**: recorded on every contributed row; `installed-activities` by default.

---

## Events

This module declares no `IEvent` types. It handles none directly; its source is pulled by the
reconciliation feature's handler.

---

## Cross-references

- Reconciliation lifecycle + the source contract: [`Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md`](../Elsa.Activities.Design.Reconciliation/EXTENSION_POINTS.md).
- Activity classes, `AddActivity` and the registry: `Elsa.Activities.Contracts`.
- Repo-wide index: [`../../../../../../EXTENSION_POINTS.md`](../../../../../../EXTENSION_POINTS.md).
- Constitutional basis: §2.6.1 (DI-source), §E2.8 (author semver).
