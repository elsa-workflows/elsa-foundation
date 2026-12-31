# Elsa.Activities.Design.Reconciliation.Clr

A reconciliation **source** (§2.6.1 DI-source pattern) that contributes one catalog row per installed activity, read from
the shell's `IActivityRegistry`. A feature installs an activity with `services.AddActivity<T>()`, or the
activities of a source with `services.AddActivitySource<T>()`. The source plugs into the
reconciliation lifecycle owned by `Elsa.Activities.Design.Reconciliation` without depending on that feature project.

## What this feature provides

- **`ClrActivityReconciliationSource`**: `IActivityReconciliationSource` with `SourceKind => "CLR"`. It returns one
  `ActivityVersionReconciliationModel` per registration, with provider and consumer key `elsa.activity-registry`
  (`ActivityRegistry.CatalogConsumer`). The row's payload is the contract in the registration's
  `ActivityDescriptor`, without labels, editors and options. The inputs, outputs, category, icon and version of the row come
  from the same descriptor, which `AddActivity` derives from the class.
- **`ClrActivitySerializedShapeSource`**: answers which members an activity's result has (below).
- **`ClrActivityReconciliationFeature`**: registers both.

Design facets hold the rest. `elsa.activity-icon`, from `[Activity(Icon = …)]`, is presentation, which another build may
change. `elsa.activity-presentation-build` names the package versions that the presentation comes from, so that the newest
wins ([ADR 0107](../../../../../../docs/adr/0107-an-activity-version-fixes-its-contract-not-its-wording.md)). `[ReplacesActivityType("…")]` on the class gives `elsa.replaced-activity-types` v1,
payload `{ "typeNames": [...] }`, which the Elsa 3 converter reads to find a rebuilt custom activity. That facet is part of the contract:
adding or removing a declaration needs a new activity version.

## Outgoing serialized member queries

The metadata contribution describes an exact admitted CLR activity result/projection, including typed
whole results without named Output declarations. Boundary/variable/current-item types are admitted
through the same configured selectable type and capability catalogs in API and endpoint-free hosts.
No alias is installed or resolved through Runtime. The caller retains resource and disclosure authority.

Type admission alone does not establish serialized member names for a Workflow input, variable or current
item. Request seeding preserves caller JsonElement keys and uses default System.Text.Json for CLR values
(`RuntimeWorkflowStateSeed.Serialize`); expression materialization also uses default JSON options. Those
keys can differ from the activity completion profile. For an admitted type with readable members, or a
List, Array, HashSet or Dictionary of one (members on the item or map value), this contribution returns
`Declared` (`activity.shape.declared-type`): advisory member names for
expression completion, which validation and the Activity Data picker treat as Unknown. Otherwise it
returns Unknown with `activity.shape.serialization-profile-unbound`, retaining an admitted whole type but
no selected type for a nonempty member path. Literal exact-key reads remain available with deferred fit; no source is
normalized or case-folded. A future owner with an authoritative schema/profile can contribute the same port.

For an admitted activity result, the reader uses the unchanged activity-value profile and metadata-only
serialized names, ignores, conditional omission, outgoing nullability and collection facts. It constructs
no DTO, attribute or converter and invokes no getter. Unsupported or opaque contracts remain unknown; missing or mismatched source
assets remain unavailable. Limits bound the returned depth and one global member budget. Literal path
segments retain dots and empty names, and selected subtrees preserve nullable/optional prefix facts.

Profile/source/metadata revisions are separate from existing catalog hashes. Metadata revisions cover
consulted declarations, inherited/interface/attribute assets and framed returned facts; file/module
identity is the loaded module version id, so a query reads no files. The shape query needs the existing
catalog hasher to verify exact result-source projections; without that authority it returns unavailable.

## Registration

Compose the feature alongside `ActivitiesDesignReconciliationFeature`; its `CollectActivityVersions` finds the source in DI.

When the Publishing bridge is composed, one source-owned version is committed atomically as catalog
version, provider-source authority, immutable executable template, publication, layout, and source
reference. Reconciliation never reclassifies CLR-discovered content as Design-owned authoring. Repeating
an identical pass is a no-op; if a matching catalog version predates publication, the same bridge heals
the missing publication artifacts without changing the version identity.

## Options

- **`ClrReconciliationOptions.SourceId`**: the source identity recorded on every contributed row, `installed-activities` by
  default. Hosts that share a catalog but install different activities need different identities.

## Constitutional basis

§2.6.1 (DI-source pattern), §E2.8 (author-controlled semver).
