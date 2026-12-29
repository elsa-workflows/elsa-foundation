# Serialization rule

Every ordinary JSON option set derives from the read-only `JsonBaseline.Options` in
[`Elsa.Serialization.Core`](../foundation/Serialization/src/Core/JsonBaseline.cs). Use `JsonBaseline.CreateCopy()`
when an owner needs its own resolver or a registered wire-format converter. Modules contribute resolvers for their
owned contracts; they do not change host-wide HTTP JSON settings.

The baseline writes camelCase CLR member names, reads those names exactly, preserves dictionary keys and explicit
nulls, and uses strict JSON numbers. Carried `JsonElement` data keeps its original spelling, whitespace, number tokens
and escapes through writes and reads. Changed data uses the relaxed encoder. These rules also apply to HTTP and
persistence owners; crossing a boundary does not justify a different data contract.

```csharp
var options = JsonBaseline.CreateCopy();
var json = JsonSerializer.Serialize(ownedRecord, options);
var record = JsonSerializer.Deserialize<OwnedRecord>(json, options);
```

`IPayloadSerializer` remains the injected owner serializer where a component already uses it. Its options derive
from the same baseline. Its configured ordering and alias converters are recorded below, rather than granting every
caller an unrestricted option set.

## Typed user values, equality and hashes

A conversion to or from a user CLR type uses `JsonConversionContract`, selected on the type or input member with
`JsonConversionAttribute`. The default is camelCase, exact matching and unmatched-member warnings. API wire dates
require an explicit offset; user conversion and API write modes have distinct rules for `DateTimeKind.Unspecified`.
A value converted to an enum type itself (an enum input, for example) whose type has no converter of its own reads from
its number or from the exact name a member declares (the activity
catalog records enum defaults and options by name); other casing and flags lists are refused, an enum with its own
converter reads through it, and writing stays a number. The codes are listed under [JSON diagnostics](#json-diagnostics).

`JsonShapeIgnoreAttribute` on a property keeps a serialized member out of the shape an author selects from. The member
is still read and written; it is not offered in Studio. An input that picks it from an activity's result is a validation
error on the draft, and a draft with that error cannot become a version, so it is never published. Only that pick is
checked against the shape: an expression that takes the whole result, and a pick from a variable that holds the value,
are not. The attribute works where the shape of the type that declares the property is read. A type whose shape is not
read (one with a converter, a conversion contract, number handling or polymorphism, on itself or a base type) offers no
members. A read below it follows the rules for a member of unknown shape, with or without the attribute: it is admitted,
unless the input asks for an explicit conversion, which needs a typed member. Use it for a member below an activity's
result that travels on the wire and never holds a value an author could read.

Data-carrying API, store and message members use `JsonElement` or `JsonNode`. Typed owner metadata stays typed.
Do not deserialize raw data into `object`, a dictionary or a convenient POCO merely to retain or forward it.
An explicit conversion validates the requested type while the retained data keeps its original representation.

Use `JsonCanonicalForm.Equals` to compare JSON values. Every JSON hash or fingerprint goes through `JsonHashInput`,
including JSON components of framed and keyed protocols. Its independent fixed option set is the sole hash-profile
entry below. Canonical bytes belong to equality and hashing; they do not replace the bytes of stored or forwarded
data. See [ADR 0091](adr/0091-json-data-passes-through-unchanged-and-every-serializer-derives-from-one-baseline.md).

Runtime activity-state hashes interpret only the owner's `workflowStateEffects` and
`workflowStateEffectReceipts` metadata strings as JSON. Executable/template hashes likewise interpret
`workflowStateEffects` and `runtime.mayWriteVariables` only on actual nodes, following child slots.
Malformed recognized text is refused from its original UTF-16 input. Ordinary metadata and user-data strings
remain strings; the executable's `accessesWorkflowState` and `runtime.mayWriteEveryVisibleVariable` flags are
bound as ordinary strings. These hash projections never rewrite stored metadata or filter future fields.

Physical checksums remain byte checks: `EfMigrationPlan.ManifestSha256`, captured closure-file digests, exact transport copies and the activity authority row witness
detect changes to stored bytes even when JSON values are equal. `ActivityAuthorityIntegrity` binds raw and auxiliary
JSON spellings, token columns and decoded scalars using the length-framed UTF-16 recipe verified by SQL Server's
`HASHBYTES` predicate, including scalars above 4,000 characters. It is not a content hash or JSON value identity.
The paired authority columns are compared with the provider's ordinal collation before paging and ordinally after
hydration. Replacing this witness with canonical JSON would hide physical drift and invalidate the SQL verifier.
Semantic package-manifest catalog hashes still use `JsonHashInput`; a file's JSON extension alone grants no exemption.

## Boundary contract review

`JsonDataBoundaryArchitectureTests` discovers generated contexts across every shipping C# source root, then inspects
their actual constructed metadata. The [wire pins](../tests/Architecture/Tests/Baselines/json-wire-contracts.json)
make a new root, member, wire name, converter, nullability rule or polymorphic alternative require review. A mismatch
prints each changed shape and retains the full current graph under the temporary evidence directory named in the
failure. Updating a pin is a reviewed contract change, not permission to call the new member metadata.

The guard also pins these semantic roles separately:

| Member or contract | Role |
|---|---|
| `ArgumentValue.Value`, `ActivityArgumentValue.Value` | Carried literal/default data, held as JSON; CLR producers explicitly apply their scoped conversion contract. |
| `ValueEnvelope.InlineValue` | Carried runtime data, held as JSON. Envelope admission and null/missing policies remain S-2-owned. |
| `ScriptBodyWriteSet.WorkflowState`, `ScriptWorkflowStateEffects` | Parser-produced capability/effect flags and authored output names; this analysis projection contains no assigned values. |
| `ActivityExecutionInspectionView.WorkflowStateEffects` / `.WorkflowStateEffectReceipts`, `ActivityExecutionInspectionSummaryView.WorkflowStateEffects` / `.WorkflowStateEffectReceipts`, `StepWorkflowStateEffectReceipt` | Accepted-effect kinds and value-free evaluation attribution: engine attempt/time, transition and known kinds. Nested arbitrary data is not admitted by this classification. |
| `WorkflowInstanceSummaryView.InstanceName` | Owned instance identity scalar, disclosed under the same sensitive-value permission as correlation identity. |
| `WorkflowInstanceDetailsView.Outputs`, `WorkflowOutputView.Value` | A named map of owned output records; the member converter preserves authored output names and each record's data remains JSON. `WorkflowOutputView` is also an explicit owner-context root. |
| `WorkflowInstanceDetailsView.Variables` / `.Inputs`, `WorkflowValueView.Value` | Lists of owned value records (spec 1266), ordered by name: the current workflow variables and the inputs the run was started with. Each record's value is carried JSON, as an output's is, and is omitted when redacted or when it is `null` or absent. |
| `AssistantContextAttachment.Content`, `AssistantActionProposal.Operations[*]` | Detached JSON data. Proposal operation roots are objects. |
| `AssistantStreamEvent.Payload` | Owned event protocol alternatives described by `AssistantSseJsonContext`; their nested carried data remains JSON. It is not an arbitrary workflow-data slot. |
| `AssistantToolCallOutcome.Result` | The owned `AssistantToolResult` protocol projection; its payload data remains JSON. |
| `RuntimePreflightProblemDetails.Diagnostics` | An owned diagnostic projection; its three current producers supply empty lists. No arbitrary data producer is admitted by this role. |
| `ActivityLayoutRecordsPayload`, `ActivityNodePresentationPayload` | Owner converters for layout/presentation request alternatives, including named node metadata. |

These are exact member/contract classifications. They grant no subtree or dictionary exemption. The generated-wire
graph is one part of enforcement; persistence document bindings, message codecs and producer/converter source
closures must also be checked before spec 1207 is complete. Retain the real API/store round trips alongside the
structural controls; shape inspection alone does not prove data passes through unchanged.

## Types are stored by alias

Type identity is alias-based, everywhere. A workflow Variable/Input/Output persists its type as a
`TypeReference { Alias, CollectionKind }` (plain data, serialized natively); the compiled-Type path
(`TypeJsonConverter`) is alias-only too. An activity is stored by its registered type key and version, never by a CLR
type name. Every alias resolves to a CLR type via `IWellKnownTypeRegistry`
under the shared `TypeAliasConvention` (a reserved bare alias for BCL primitives, otherwise the dotted
`Type.FullName`). No persisted shape carries an assembly name or version — the former decomposed
`TypeInformation` (namespace/assembly/version) has been removed, so a package bump never breaks
resolution or construction.

## Owner composition

An owner may add a resolver for its own contracts or a converter required by its established metadata format.

## JSON rules

Every option set starts from `JsonBaseline.Options` and changes only the settings that its format needs. A hash of JSON
comes from `JsonHashInput`. HTTP, EF value converters, expression helpers and runtime persistence follow the same rule.

`JsonSourceRuleTests` enforces this. It reads the source of every shipped project in seconds, and refuses options built
without the baseline, `JsonSerializerDefaults`, `JsonSerializerOptions.Web` and `Default`, and a plain SHA or MD5 over
serialized JSON. The few files that may do otherwise are listed in the test, each with its reason. They are mostly packages
that may not reference `Elsa.Serialization.Core`, and readers of another product's format.

`JsonHashInput.Hash<T>` builds the type's serialization metadata for every call, so that it never keeps a type of an
unloadable assembly alive. Code that hashes one type on a hot path keeps a `JsonHashInput.CreateContract<T>()` in a
static field instead; the hash is the same. Use a contract only for a type that is serialized by its declared types
alone, with no `object` or polymorphic member, element or dictionary value at any depth.

`JsonHashOwnerGoldenTests` pins the hashes that are stored or shared between versions. Each example holds a fixed input
and a value computed by an independent Python recipe. When you add such a hash, add an example for it.

The Runtime EF persistence owner keeps a baseline-derived durability format independent of startup-contributed
`IPayloadSerializer` converters. Its retained JSON data still passes through raw. Scoped user conversion is selected by
code on the type or input member through `JsonConversionContract`.
A carried `JsonElement` is written raw. Canonical bytes are used only for equality and hashes.

Before Elsa 4's first stable release, the approved S-9 migration regenerates changed stored fixtures and stored
executables in place. It adds no old-hash verifier, format upcaster, family bump or runtime compatibility check.
From the first stable release, `JsonHashInput` and every hashed contract freeze; a change needs an explicit decision
covering identity, versioning, migration and verification. Runtime wire fixtures freeze at that release too. This
pre-stable rule applies beside the Distributed gate below, rather than claiming that today's fixtures are immutable.

## JSON diagnostics

| Code | Severity | When | Names |
|---|---|---|---|
| `json-unmatched-member` | warning | A JSON key matches no member under the effective conversion contract | key path, target type |
| `json-unmatched-member-refused` | refusal | The same, under a scoped contract that selects strict handling | key path, target type |
| `json-unmatched-coverage-unavailable` | info | A custom converter gives no matching information, so unmatched keys are not checked for that type | target type, converter |
| `json-datetime-offset-missing` | refusal (400 at an API) | A date-time without `Z` or an offset reaches an Elsa API or a conversion to an instant, or an `Unspecified` `DateTime` is written through a conversion contract | path, target type |
| `json-integral-conversion-refused` | refusal | A floating-point CLR value is passed to an integral target without an explicit conversion | path, target type |
| `json-depth-exceeded` | refusal | Carried JSON would exceed the effective serializer or enclosing writer depth limit, before any raw value is written | root path, enclosing depth, depth limit; no carried keys or values |
| `ELS3-LITERAL-KEY-AMBIGUOUS` | refusal | An Elsa 3 literal has keys that differ only in case and both fit one member | node, input, the keys |
| `ELS3-LITERAL-KEY-REWRITTEN` | info | An Elsa 3 literal key was rewritten to the exact JSON name | node, input, old and new key |
| `ELS3-LITERAL-DATE-OFFSET-MISSING` | refusal | An Elsa 3 date literal or default has no offset and the date interpretation is `Refuse` | node, input or variable, the value |
| `ELS3-LITERAL-DATE-INTERPRETED` | warning (`AssumeUtc`) or info (`SourceTimeZone`) | An offset was written into an Elsa 3 date literal | node, input or variable, old and new text |
| `ELS3-LITERAL-DATE-WALL-CLOCK` | warning | An Elsa 3 date literal with `Z` or an offset is bound to a `DateTime` or `DateOnly` member, or a non-literal expression is bound to any date member, so the hour or date may differ from what Elsa 3 showed | node, input or variable |

The files that may build JSON options without the baseline are listed in `JsonSourceRuleTests`, each with its reason.

## Changing the format of saved runtime state

Runtime state (bookmarks, executables, execution/scheduler/operational/control-plane/incident/durable-value
state, checkpoint commits, the post-commit outbox, the durable scheduler work queue, workflow trigger
bindings) must be able to evolve without silently breaking already-suspended workflows. The contract:

- **EF Core migrations are the mechanism.** Each module owns its own migrations set and its own
  `__EFMigrationsHistory_*` table, applied or validated on shell activation according to the module's
  `EfMigratePolicy`. See [`foundation/Persistence/src/EntityFrameworkCore/README.md`](../foundation/Persistence/src/EntityFrameworkCore/README.md)
  for the shared policy.
- **Loud enforcement on read.** A pending model change, a missing migration, or a provider mismatch fails
  shell activation rather than serving a partially readable store.
- **Every row carries its schema family's stamp, and reads go through the family's upcaster chain**
  ([spec 180](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/180-schema-upcaster-chain/spec.md)). A family declares, in its module's assembly, its current
  version and an ordered chain of upcasters (`[EfSchemaFamily(..., Upcasters = ...)]`, each upcaster an
  `IEfSchemaUpcaster` carrying `[EfSchemaUpcaster(from, to)]`). Its readable set is the current version plus every
  predecessor the chain reaches without a gap; a host's readability report credits exactly that set, and a store's
  check accepts exactly that set, because both are computed from the one declaration. A store checks the stamp first
  (`EfSchemaVersion.NotReadable(<Module>.Chain, row.SchemaVersion)`), evaluates its integrity clauses for the stamped
  version, then upcasts the row's decoded content columns together, one step at a time
  (`<Module>.Chain.Upcast<TEntity>(row.SchemaVersion, (nameof(row.A), row.A), ...)`, every declared content column of
  the table), before deserializing any of them. An upcaster works on the whole row, so one step can move data from one
  column to another, and the chain refuses a read that passes other columns than the table's declared ones, and a step
  that adds or drops one: a row is either at its stamp or wholly upcast (#2144). A stamp outside the readable set,
  below a gap included, is `EfSchemaVersionSkewException`; an upcaster that fails on a readable row, or returns other
  columns than it received, is corruption. A write stamps the current version on content it writes in the current format, so a
  row moves forward the next time it is written; a read never rewrites anything. A chain with a gap, a duplicate, a
  branch or a cycle, or one that does not end at the current version, fails the module's registration at startup
  (the build-time check is pending #2606). The two design contexts whose
  content EF deserializes in value converters read their current version alone and declare no chain.
- **A family declares which of its columns are content.** Beside `[EfSchemaFamily]`, `[EfSchemaContent(family,
  typeof(Entity), columns...)]` names the columns a read upcasts before it deserializes them and a write that changes
  them restamps; `[EfSchemaIntegrity(family, typeof(Entity), column, reason)]` names a document column compared as the
  bytes it was stored with, never upcast, and records why. Every document column of a stamped table is one or the other
  (`EfSchemaContentDeclarationTests`, against every module's model on every provider). Every read of a content column
  goes through the chain or deserializes nothing, and every write that changes one, bulk updates included, restamps
  the row; both hold by review until #2606 restores compiled checks. A column that restates
  part of a row's content and is compared with it, such as a bookmark's payload or a checkpoint marker's id sets, is
  content, so both sides of the comparison are in one format.
- **Historical clustered runner wire format.** The previous engine's placement and transport payloads were
  checked against committed `Fixtures/v1/*.json` expectations. Use the installed version and its matching wire
  fixtures when inspecting or draining an old installation.
  [Previous distributed workflow suite](https://github.com/elsa-workflows/elsa-foundation/tree/18a16dee878106ac525aa9a861d851a200e43c55/essentials/tests/Workflows/Runtime/Distributed/Tests)

## Changing what is stored

Renaming a property, an enum value or a class can break data that is already stored, while everything still compiles. So
the stored forms are recorded in files, and tests compare the product with them:

| Recorded | Where | Command that records the new form |
|---|---|---|
| The JSON of every stored document: member names, kinds of values, enum values, type aliases, the enum columns, and the names and prefixes the engine stores | [`StoredData/Contracts`](../foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests/StoredData/Contracts) | `ELSA_UPDATE_STORED_DATA_CONTRACTS=1 dotnet test foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests --filter StoredDataContractTests` |
| Type keys, inputs, outputs, outcomes and structures of the activities | [`activity-contract-surface.baseline.json`](../modules/Activities/tests/Design/Tests/Contracts/activity-contract-surface.baseline.json) | `ELSA_UPDATE_ACTIVITY_CONTRACT_BASELINE=1 dotnet test modules/Activities/tests/Design/Tests --filter ActivityContractSurfaceSnapshotTests` |
| Hashes | [`HashVectors`](../foundation/Serialization/tests/HashVectors/README.md) | change the generator and run it |
| Compiled executables | [`CompilerGoldens`](../modules/Workflows/tests/Publishing/Api/Tests/Fixtures/CompilerGoldens) | `UPDATE_COMPILER_GOLDENS=1 dotnet test modules/Workflows/tests/Publishing/Api/Tests --filter WorkflowExecutableCompilerGoldenTests` |

**You didn't mean to change what is stored.** Keep the stored name with `[JsonPropertyName]` or
`[JsonStringEnumMemberName]`, or keep the number of the enum value. An enum value that is stored as a number can get
another name: record the contract again, and nothing else is needed. Never give the number of an old value to a new one,
because CI can't tell that from another name.

Most classes can be renamed or moved: at most, their name changes in the lists of
[`StoredData`](../foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests/StoredData), and the contracts stay
the same. Two kinds of classes have a name that is stored itself:

- A type that a workflow stores by its alias. The alias is its full name, so keep that, or keep the old namespace in the
  alias with the assembly metadata `Elsa.TypeAliasNamespace`.
- The nodes and bindings of a compiled workflow. A saved run holds their names
  ([`RecoveryMaterial.cs`](../engine/src/Model/RecoveryMaterial.cs)), and
  [`RetryAfterUpgradeTests`](../engine/tests/Hosting/Tests/RetryAfterUpgradeTests.cs) fails when one changes.

**You did mean to.**

1. Change the code and record the new form with the command above. Read the diff of the recorded file: it is what
   reviewers approve.
2. Something new, such as an optional member or another enum value, needs nothing more. When something recorded is
   gone or different, or an existing object gets another required member, add a note `<topic>.md` in
   `foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests/StoredData/Changes`. It names each recorded file that changed
   and has these two sections. CI fails without it (`tools/ci/stored_data.py`).

   ```markdown
   ## What changes and why

   ## What happens to stored data
   ```

   The second section says whether stored data is migrated, generated again or no longer readable, and how you know:
   the test of the upcaster, the publish that compiles the executable again, or the decision to start with an empty database.

3. When you add a column that holds a document, declare it with `[EfSchemaContent]` and list its document in
   `StoredColumns.cs`. The test names every declared column that is missing there. When a store writes an enum value to
   a plain number or text column, list the column in `StoredEnums.cs`.

The tests don't see everything:

- a store that starts to write another type to its column, a column missing from `StoredEnums.cs`, or an envelope or
  anonymous object that code writes around a document;
- whether a member can be null, and which enum values are keys of a dictionary;
- a new document in the engine's own tables, which have no declared columns. Add it to `EngineDocuments.cs` by hand;
- a text constant that a store writes and that `EngineDocuments.cs` doesn't list, such as the name of a job;
- an existing activity that gets another required input.

### How to change a persisted runtime state record

The tables are [frozen for 4.0](../tools/ef/README.md#the-schema-is-frozen-for-40), and until 4.0 ships as a stable
release every family stays at its baseline version. A change to the content of a column is still possible, as described
above: installations with the older content start with an empty database and publish again.

From 4.0 on, a change to what a family stores is a new version of that family ([spec 180](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/180-schema-upcaster-chain/spec.md)):

1. Bump the family's `SchemaVersion` constant, and add one upcaster from the previous version to the end of its
   declared chain, beside the family's store code. It is a pure function of the row it receives (FR-019) and preserves
   every identity the row carries (FR-020). It receives every content column the family declares for the row's table
   and returns the same columns, changing the ones it has a change for and returning the rest as it received them,
   including a column a later version added, which is null on the rows it reads. A new document column is declared with
   `[EfSchemaContent]`, or `[EfSchemaIntegrity]` with its reason, and every store read of that table names it.
2. Keep the change expand-only, for content as for migrations: a renamed, retyped or restructured member is split
   across two versions (FR-027), and an executable's identity-hashed format never changes in place (FR-028).
3. Gate every integrity clause for a projection the version introduces on the row's stamp
   (`<Module>.Chain.IsAtOrAfter(row.SchemaVersion, "<version>")`), since an older writer left it unset (FR-008).
4. Commit the upcaster's fixture pair under `Fixtures/SchemaUpcasters/<family>/<from>-to-<to>/` in the module's
   test project - one row per table, `<table>.source.json` and `<table>.expected.json`, each a JSON object of the row's
   content columns, the table named by its entity type - record it in
   `tests/Architecture/Tests/Baselines/schema-upcaster-fixtures.sha256`, and prove the
   upcast, the old-format round trip and the store's read of the source fixture (FR-022) with a test class deriving
   directly from `EfSchemaUpcasterProof<TUpcaster, TValue>(family, store)`, compiled in from
   `EfSchemaUpcasterFixtureSupport.cs`. The base class holds all three proofs; the module supplies only the store's
   half, as `SyntheticOrders.cs` does for the synthetic family. Every upcaster needs a pair and such a class, every
   committed pair needs a class that proves it, and a recorded fixture is never edited or deleted; these hold by
   review until #2606 restores a compiled check.
5. When the upcaster reaches a column the stores edit in place, as Identity's coordinators edit a user's registries,
   the write upgrades the whole row first, upcasting every content column and restamping it, so a stamped row is never
   partly in an older format (FR-014). An in-place content write restamps its row, directly or through a helper that
   does, and a restamp assigns every declared content column of its row from upcast values (#2144); both hold by
   review until #2606 restores a compiled check.

## Related runtime formats

The sections below are not about the serializer rule itself. They document persisted runtime formats that must evolve under the same rules, and are kept here until they move to the runtime docs.

### Stimulus routing indexes

The trigger + stimulus-routing feature (`WorkflowsRuntimeTriggersFeature`) adds one new persisted document
kind. It routes through the same bridge serializer and versioning as every other runtime kind.

- **Document kind `workflowTriggerBinding` (current/minimum version 2).** A durable index entry written at **publish
  time** mapping an external stimulus identity `(stimulusType, stimulusHash)` to a start-trigger activity
  inside a *pinned, published* executable — the piece Elsa 4 was missing that made "start a workflow from
  an external event" impossible. It is indexed over the published artifact, never the mutable authored
  definition. The binding also carries its publication, slot, provider-cardinality, and prepared/active authority.
  Two indexes back it: one over `stimulusHash`, the cross-artifact fan-out used by the router to start every
  workflow waiting on a stimulus, and one over `artifactId`, used to replace an artifact's bindings on
  republish. Writing an unroutable published trigger (a trigger node whose stimulus
  cannot be derived) **fails the publish** rather than persisting a trigger that can never fire.

### An accepted trigger request starts each workflow once

An HTTP request, a published Event or a schedule occurrence is accepted as one outbox item per trigger. Its id
(`RuntimeStandaloneIngressSource.BuildOutboxItemId`) derives from the scope, the tenant, the trigger, the source
family and the source key, so a repeated request finds the accepted item and starts nothing new. Each workflow that
the item starts has an identity (`RuntimeSubscriptionStartIdentity`) derived from the item id and the subscription,
so a delivery that is repeated after a crash, or by another node whose claim took over, names the same start.

The source key of a standalone schedule is its occurrence key,
`recurring-resource:v1:{ScheduleId}:{generation}:{occurrenceTicks}`, as `RecurringTriggerSchedule.BuildOccurrenceKey`
builds it. It names the schedule, its generation and the occurrence, not the workflow publication.

These ids are persisted, and a repeat is recognized only by deriving the same id again. A changed derivation starts
every repeated request a second time, so add a new version beside the old one instead of editing it.

### Published executables are saved durably

A published workflow compiles to a `WorkflowExecutable` artifact. The Runtime artifact EF provider stores it through
[`EfWorkflowExecutableStore`](../engine/src/Runtime/Persistence/Artifacts/EntityFrameworkCore/Stores/EfWorkflowExecutableStore.cs)
over the `IWorkflowExecutableStore` seam. Its payload carries the compiled workflow-scope variable
declarations (`workflowVariables`, #972), the pinned activity contract, and the explicit input-nullability
data required by typed value flow. The
`InMemory` executable store registered by `WorkflowsPublishingFeature` is a `TryAdd` default that the
Runtime artifact EF persistence feature overrides. When durable persistence is composed, publishing is durable
by construction. The publication flow saves the compiled artifact before switching its activation slot and making
its prepared trigger and schedule projections active. The [retained publication restart test](../engine/tests/Runtime/Persistence/EntityFrameworkCore/Tests/SharedPersistenceCompositionTests.cs)
reopens the same file-backed SQLite database with a fresh service provider and checks the artifact, slot, and
projections.

There is intentionally **no**
Publishing-owned executable store or manifest — a second store writing the same kind under different options
would be a wire-level format divergence, exactly the hazard the single owning module exists to prevent.

## Background

Programme codes previously in headings: the stimulus routing indexes were roadmap unit **W7** (findings **E3-1** and **E3-5**, the cross-execution fan-in); durable published executables were **DS-2** / **W17**.

Related: [Recovering after a crash](runtime-durable-resumption.md) · [Elsa glossary](glossary/elsa.md)
