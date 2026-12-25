# Serialization rule

Every ordinary JSON option set derives from the read-only `JsonBaseline.Options` in
[`Elsa.Serialization.Core`](../essentials/src/Serialization/Core/JsonBaseline.cs). Use `JsonBaseline.CreateCopy()`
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
their actual constructed metadata. The [wire pins](../essentials/tests/Architecture/Tests/Baselines/json-wire-contracts.json)
make a new root, member, wire name, converter, nullability rule or polymorphic alternative require review. A mismatch
prints each changed shape and retains the full current graph under the temporary evidence directory named in the
failure. Updating a pin is a reviewed contract change, not permission to call the new member metadata.

The guard also pins these semantic roles separately:

| Member or contract | Role |
|---|---|
| `ArgumentValue.Value`, `ActivityArgumentValue.Value` | Carried literal/default data, held as JSON; CLR producers explicitly apply their scoped conversion contract. |
| `ValueEnvelope.InlineValue`, `WorkflowExecutionCommand.Payload` | Carried runtime data, held as JSON. Envelope admission and null/missing policies remain S-2-owned. |
| `ScriptBodyWriteSet.WorkflowState`, `ScriptWorkflowStateEffects` | Parser-produced capability/effect flags and authored output names; this analysis projection contains no assigned values. |
| `ActivityExecutionInspectionView.WorkflowStateEffects` / `.WorkflowStateEffectReceipts`, `ActivityExecutionInspectionSummaryView.WorkflowStateEffects` / `.WorkflowStateEffectReceipts`, `StepWorkflowStateEffectReceipt` | Accepted-effect kinds and value-free evaluation attribution: engine attempt/time, transition and known kinds. Nested arbitrary data is not admitted by this classification. |
| `WorkflowInstanceSummaryView.InstanceName` | Owned instance identity scalar, disclosed under the same sensitive-value permission as correlation identity. |
| `WorkflowInstanceDetailsView.Outputs`, `WorkflowOutputView.Value` | A named map of owned output records; the member converter preserves authored output names and each record's data remains JSON. `WorkflowOutputView` is also an explicit owner-context root. |
| `WorkflowInstanceDetailsView.Variables` / `.Inputs`, `WorkflowValueView.Value` | Lists of owned value records (spec 1266), ordered by name: the current workflow variables and the inputs the run was started with. Each record's value is carried JSON, as an output's is, and is omitted when redacted or when it is `null` or absent. |
| `WeaverContextAttachment.Content`, `WeaverActionProposal.Operations[*]` | Detached JSON data. Proposal operation roots are objects. |
| `WeaverStreamEvent.Payload` | Owned event protocol alternatives described by `WeaverSseJsonContext`; their nested carried data remains JSON. It is not an arbitrary workflow-data slot. |
| `WeaverToolCallOutcome.Result` | The owned `WeaverToolResult` protocol projection; its payload data remains JSON. |
| `RuntimePreflightProblemDetails.Diagnostics` | An owned diagnostic projection; its three current producers supply empty lists. No arbitrary data producer is admitted by this role. |
| `ActivityLayoutRecordsPayload`, `ActivityNodePresentationPayload` | Owner converters for layout/presentation request alternatives, including named node metadata. |
| `EtlPipelineV2` | Its owner converter writes the explicit pipeline protocol; carried connector/configuration values remain JSON. |
| `StimulusResumeRecipient` | A user task record carries its resume recipient. The owner converter reads and writes a typed projection of identifiers, a stimulus hash and times, validates what it reads, and carries no free-form data. |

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

`JsonHashOwnerGoldenTests` pins the hashes that are stored or shared between versions. Each example holds a fixed input
and a value computed by an independent Python recipe. When you add such a hash, add an example for it.

The Runtime EF persistence owner keeps a baseline-derived durability format independent of startup-contributed
`IPayloadSerializer` converters. Its retained JSON data still passes through raw. Scoped user conversion is selected by
code on the type or input member through `JsonConversionContract`.
A carried `JsonElement` is written raw. Canonical bytes are used only for equality and hashes.

Before Elsa 4's first stable release, the approved S-9 migration regenerates changed stored fixtures, migrations and
stored executables in place. It adds no old-hash verifier, format upcaster, family bump or runtime compatibility check.
From the first stable release, `JsonHashInput` and every hashed contract freeze; a change needs an explicit decision
covering identity, versioning, migration and verification. Runtime wire fixtures freeze at that release too. This
pre-stable rule applies beside the Distributed gate below, rather than claiming that today's fixtures are immutable.

## JSON diagnostics

| Code | Severity | When | Names |
|---|---|---|---|
| `json-unmatched-member` | warning | A JSON key matches no member under the effective conversion contract | key path, target type |
| `json-unmatched-member-refused` | refusal | The same, under a scoped contract that selects strict handling | key path, target type |
| `json-unmatched-coverage-unavailable` | info | A custom converter gives no matching information, so unmatched keys are not checked for that type | target type, converter |
| `json-datetime-offset-missing` | refusal (400 at an API) | A date-time without `Z` or an offset reaches an Elsa API or a conversion to an instant, or an `Unspecified` `DateTime` is written through a conversion contract (FR-016, FR-016c) | path, target type |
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
  `EfMigratePolicy`. See [`essentials/src/Persistence/EntityFramework/README.md`](../essentials/src/Persistence/EntityFramework/README.md)
  for the shared policy.
- **Loud enforcement on read.** A pending model change, a missing migration, or a provider mismatch fails
  shell activation rather than serving a partially readable store.
- **Every row carries its schema family's stamp, and reads go through the family's upcaster chain**
  ([spec 180](../specs/180-schema-upcaster-chain/spec.md)). A family declares, in its module's assembly, its current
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
  The rest of the Runtime EF Core module (bookmarks, executables, execution/scheduler/operational/
  control-plane/incident/durable-value state, checkpoint commits, the post-commit outbox, the durable
  scheduler work queue, workflow trigger bindings) has no such fixture today; its state-record shapes are
  covered by the migration and read-enforcement rules above, not by a round-trip payload comparison.

### How to change a persisted runtime state record

Until 4.0 ships as a stable release, migrations are regenerated and every family stays at its baseline version
([ADR 0078](adr/0078-workflow-executions-are-virtual-actors-and-cluster-membership-is-a-foundation-contract.md),
Consequences): alter the entity and its model configuration, regenerate the module's migration for every provider
it ships, update the payload expectation, and treat installations carrying the older generation as
reset-and-republish upgrades.

From 4.0 on, a change to what a family stores is a new version of that family ([spec 180](../specs/180-schema-upcaster-chain/spec.md)):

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
   `essentials/tests/Architecture/Tests/Baselines/schema-upcaster-fixtures.sha256`, and prove the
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
kind and two cross-cutting (across-execution / across-artifact) indexes. Both route through the same bridge
serializer and versioning as every other runtime kind.

- **Document kind `workflowTriggerBinding` (current/minimum version 2).** A durable index entry written at **publish
  time** mapping an external stimulus identity `(stimulusType, stimulusHash)` to a start-trigger activity
  inside a *pinned, published* executable — the piece Elsa 4 was missing that made "start a workflow from
  an external event" impossible. It is indexed over the published artifact, never the mutable authored
  definition. The binding also carries its publication, slot, provider-cardinality, and prepared/active authority.
  Two indexes back it: one over `stimulusHash`, the cross-artifact fan-out used by the router to start every
  workflow waiting on a stimulus, and one over `artifactId`, used to replace an artifact's bindings on
  republish. Writing an unroutable published trigger (a trigger node whose stimulus
  cannot be derived) **fails the publish** rather than persisting a trigger that can never fire.
- **New `by-stimulus` index on the existing `bookmarkState` kind.** Added additively so a single stimulus
  can resume *waiting instances across executions* (fan-in), not only within one `workflowExecutionId`.
  No version bump or upcaster is needed: the state record shape is unchanged; only a new index was declared.
- **New `by-parent-activity-execution` index on the existing `activityExecutionState` kind (#514 / #413 item 3).**
  Added additively so a composite (e.g. a `Parallel` fork/join) can read only the activity-execution states
  *directly parented by it* via `IActivityExecutionStateStore.ListByParentAsync`, instead of loading every
  activity-execution state in the workflow and filtering in memory — the join fires once per branch completion,
  so the whole-workflow read made it O(branches × workflow states). The index is a keyword over the **already
  persisted** parent identity. No payload change is needed: the state record shape is unchanged; only a new
  index was declared, so there is no payload to re-freeze — an unchanged shape is the wire-safety proof.
  The store queries the parent index and then applies a defensive
  in-memory `workflowExecutionId` filter, so the full `(workflowExecutionId, parentActivityExecutionId)` semantics
  hold identically across providers without relying on parent activity-execution ids being globally unique.

### Stimulus START idempotency is at-least-once

Stimulus delivery is an at-least-once world (a stimulus can be delivered more than once). The router's START
path dedups **only when an `idempotencyKey` is supplied**. Each matching start is then a keyed start
(`KeyedWorkflowStartIdentity`, #2195): the workflow execution id, and the start command and envelope ids, derive
from the key and the matched artifact, so a repeated delivery names the same execution and the start dispatcher,
which reads durable execution state, answers it as a duplicate. The guarantee is durable and cross-node: it holds
when a peer redelivers a PublishStimulus intent whose claim lapsed, and after a restart. When **no**
`idempotencyKey` is supplied the router makes **no** dedup guarantee — a duplicate delivery **may double-start**.
Callers that require start-once semantics must supply a stable `idempotencyKey`.

This replaced the earlier in-process `IStimulusStartDeduplicator`. Besides being scoped to one process, it
recorded a key before the start was dispatched, so the retry of a start whose first attempt failed was skipped as
a duplicate and acknowledged although nothing had started.

Two consequences follow from the dedupe being durable. A reused idempotency key on the stimulus API, for the same
artifact, is answered `SkippedDuplicate` permanently, on every node and after any restart; a caller wanting a second
start sends a new key. And a recurring-trigger occurrence starts its workflow at most once however often that
occurrence fires. The recurring-trigger pump relies on that: it fires each occurrence at least once, again after a
crash or a failed start (#2198), and the repeats converge on the first start.

A start that runtime admission sheds at capacity is the exception to "dispatched means started". It writes nothing
and leaves its key unconsumed, so the router reports it `Shed`, never `Started`, and a retry under the same key is a
fresh start (#2548). Each caller retries it instead of acknowledging it: the HTTP endpoint middleware and
`POST runtime/workflows/stimuli` answer `429` with `Retry-After` when every matched start was shed and nothing
resumed, the recurring-trigger pump releases the occurrence with backoff, and a `PublishEvent` delivery fails as
transient so the outbox redelivers it.

A start that its workflow's input contract refuses (#3728) also writes nothing, but a retry would be refused again, so
the router reports it `Refused` with the reason code and every caller settles instead of retrying. The other starts
and resumes of the same stimulus still run. The HTTP endpoint middleware and `POST runtime/workflows/stimuli` answer
`400` when every matched start was refused and nothing resumed, the recurring-trigger pump settles the occurrence, and
a `PublishEvent` delivery completes.

The keyed start identity is a frozen, persisted format with two versions, side by side. Its ids are
`wfexec:start:{version}:{digest}`, `command:start:{version}:{digest}` and `envelope:start:{version}:{digest}`; the
digest is the lowercase hex SHA-256 of the values `"elsa.workflow-start"`, the version and the start key (each
value's UTF-8 bytes prefixed by its 4-byte big-endian length).

- `v1` (#2195, `KeyedWorkflowStartIdentity.For`) is every keyed start except a recurring occurrence of a publication
  slot. The router builds its start key as `{idempotencyKey}:start:{artifactId}`, so one keyed stimulus that matches
  two workflows starts each of them once.
- `v2` (#2198, `KeyedWorkflowStartIdentity.ForOccurrence`) is a recurring-trigger occurrence of a schedule that
  serves a publication slot, routed with `StimulusStartKeyScope.Occurrence`. Its start key is
  `{occurrenceKey}:start`, with no artifact, and the occurrence key is
  `recurring:{slotId}:{executableNodeId}:{stimulusHash}:{occurrenceTicks}` with each id escaped (`%` as `%25`, `:` as
  `%3A`), as `RecurringTriggerSchedule.BuildOccurrenceKey` builds it. The key names the trigger, not the publication, so
  when a republish hands a due occurrence to the new publication (which serves another artifact), the new publication's
  fire and any fire the replaced publication already made converge on one start; the start dispatcher answers an
  existing `v2` execution as the duplicate whichever artifact it is pinned to. A router refuses an occurrence-keyed
  request that matches more than one binding, since the second would silently never start.
- A recurring schedule without a slot (legacy artifact-scoped indexing) keeps the key
  `recurring:{scheduleId}:{occurrenceTicks}` under `v1`.

A redelivery is recognized only by deriving the same id again, so any change to a derivation, or to the occurrence
key, silently starts every redelivered occurrence a second time. Change one by adding a new version beside `v1` and
`v2`, never by editing either; `KeyedWorkflowStartIdentityTests` pins the literals of both and of the occurrence key.

### Published executables are saved durably

A published workflow compiles to a `WorkflowExecutable` artifact. The Runtime artifact EF provider stores it through
[`EfWorkflowExecutableStore`](../essentials/src/Workflows/Runtime/Persistence/Artifacts/EntityFrameworkCore/Stores/EfWorkflowExecutableStore.cs)
over the `IWorkflowExecutableStore` seam. Its payload carries the compiled workflow-scope variable
declarations (`workflowVariables`, #972), the pinned activity contract, and the explicit input-nullability
data required by typed value flow. The
`InMemory` executable store registered by `WorkflowsPublishingFeature` is a `TryAdd` default that the
Runtime artifact EF persistence feature overrides. When durable persistence is composed, publishing is durable
by construction. The publication flow saves the compiled artifact before switching its activation slot and making
its prepared trigger and schedule projections active. The [retained publication restart test](../essentials/tests/Workflows/Runtime/Persistence/EntityFrameworkCore/Tests/SharedPersistenceCompositionTests.cs)
reopens the same file-backed SQLite database with a fresh service provider and checks the artifact, slot, and
projections.

There is intentionally **no**
Publishing-owned executable store or manifest — a second store writing the same kind under different options
would be a wire-level format divergence, exactly the hazard the single owning module exists to prevent.

## Background

Programme codes previously in headings: the stimulus routing indexes were roadmap unit **W7** (findings **E3-1** and **E3-5**, the cross-execution fan-in); durable published executables were **DS-2** / **W17**.

Related: [Recovering after a crash](runtime-durable-resumption.md) · [Elsa glossary](glossary/elsa.md)
