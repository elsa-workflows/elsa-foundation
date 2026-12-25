# Elsa3.Mapping Extension Points

## Replacement/import boundary contracts

### `IElsa3WorkflowDefinitionImporter` *(Feature contract — `Elsa3.Mapping`)*

- **Kind:** Replacement/import boundary contract.
- **Purpose:** Imports ordinary authored definitions and exposes collection-aware analyze/apply for reusable Elsa 3 workflows. A reusable workflow submitted through the single-definition path is rejected with guidance to use the collection boundary.
- **Default implementation:** `Elsa3WorkflowDefinitionImporter`.
- **Runtime boundary:** This is a Design-side migration/import surface. `Elsa.Workflows.Runtime.*` projects must not consume it.

### Replacing a mapping contract

`IElsa3DefinitionConverter`, `IElsa3NodeConverter` and `IElsa3ActivityMap` are replacement contracts: at most one
implementation each per container (framework §2.6.2). `Elsa3MappingFeature` registers its defaults with `TryAdd`, so a
host replaces one by registering its own **before** the feature, or with `services.Replace(...)`. Composing a second
registration of any of them fails shell activation with `MultipleElsa3MappingRegistrationsException`, which names every
registration. The default `IElsa3NodeConverter` is whichever `IElsa3DefinitionConverter` is composed, so the two follow
one policy. A host that replaces only one of the two converters fails shell activation with
`PartialElsa3ConverterReplacementException` whenever the registrations show it, in two cases:

- a host `IElsa3NodeConverter` beside the default `IElsa3DefinitionConverter`;
- a host `IElsa3DefinitionConverter` whose type does not implement `IElsa3NodeConverter`, beside the default node
  converter.

A host definition converter registered through a factory hides its type, so the check cannot tell whether it converts
nodes. It passes activation, and if it does not implement `IElsa3NodeConverter`, resolving the default node converter
throws `InvalidOperationException`.

Replace both: implement both contracts on one class, or register a node converter alongside the definition converter.

### `IElsa3DefinitionConverter` *(Replacement contract — `Elsa3.Mapping`)*

- **Signature:** `ValueTask<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(Elsa3ConversionRequest, CancellationToken)`.
- **Purpose:** Converts one Elsa 3 definition into Elsa 4 state plus diagnostics. The result carries a reusable
  workflow's output mappings, boundary outcomes and outcome mappings. It never throws for input or catalog content;
  only cancellation escapes.
- **Default implementation:** `Elsa3DefinitionConverter` (scoped). It also implements `IElsa3NodeConverter`.
- **When to override:** a host that needs a different conversion policy as a whole. Map changes belong in
  `IElsa3ActivityMap`.
- **Depends on it:** `Elsa3WorkflowDefinitionImporter`, `Elsa3ReusableActivityImportMaterializer` and start-time
  reconciliation (spec 235). Flowchart graph conversion (spec 239) runs inside it.

### `IElsa3NodeConverter` *(Replacement contract — `Elsa3.Mapping`)*

- **Signature:**
  - `ValueTask<Elsa3MigrationResult<Elsa3NodeConversionContext>> PrepareAsync(Elsa3ConversionRequest, CancellationToken)`;
  - `ValueTask<Elsa3MigrationResult<ActivityNode>> ConvertNodeAsync(Elsa3NodeConversionContext, Elsa3Activity, CancellationToken)`.
- **Purpose:** Converts nodes one at a time, from a definition prepared as a whole.
  - `PrepareAsync` normalizes and lowers the whole definition, exactly as `IElsa3DefinitionConverter.ConvertAsync`
    does, including flowchart graph conversion (spec 239). It fails with every diagnostic when anything is
    unconvertible.
  - `ConvertNodeAsync` maps one node and its descendants from that lowered result; a flowchart arrives with its
    connections and start node. It refuses a `FlowFork`, `FlowJoin` or `Start` node (`ELS3-ACTIVITY-UNSUPPORTED-MODE`):
    those became connections or the start node of their flowchart and have no node of their own.
  - One rule for both paths: an Elsa 3 expression is lowered or refused the same way whichever converter reaches it.
  - `Elsa3NodeConversionContext` is abstract, with a protected `(Request)` constructor: each node converter
    derives its own context to carry what its `PrepareAsync` computed, and its `ConvertNodeAsync` accepts only the
    contexts it created. The default converter's context holds the lowered plan internally, and it throws
    `ArgumentException` for a context another converter created.
- **Default implementation:** `Elsa3DefinitionConverter` (the same scoped instance).

### `IElsa3ActivityMap` *(Replacement contract — `Elsa3.Mapping`)*

- **Signature:** `IReadOnlyList<Elsa3ActivityMapEntry> Entries { get; }`, `Elsa3ActivityMapEntry? Find(string elsa3TypeName)`.
- **Purpose:** The Elsa 3 → Elsa 4 activity map: one entry per Elsa 3 type, giving its target and the rule for every
  member.
- **Default implementation:** `Elsa3BuiltInActivityMap` (singleton; the decision record `member-map.md` as data).
- **Member corrections:** optional `Elsa3MemberRule.OnAbsent`, `OnBlank` and `OnLiteralNull` init properties apply
  before source-shape normalization. The positional constructor and unconfigured custom rules retain their contract.
  Built-in HTTP status-list, positive response-status/Timer and request-content contracts are separate from the
  generic enum, time-span and String contracts a custom map can choose.
- **When to override:** to map additional Elsa 3 types centrally. For a single rebuilt custom activity, prefer
  `[ReplacesActivityType]` on the Elsa 4 activity. Any change alters converter output (spec 235's converter revision
  rule).

### Replaced Elsa 3 JavaScript functions (consumed contribution)

- **Contract:** the name of every registered `JavaScriptHostFunctionDeclaration` (Elsa.Expressions.JavaScript.Core),
  read by `Elsa3ExpressionRewriter` (#5664). No declaration or mapping: the name after the namespace prefix is the match.
- **Purpose:** an Elsa 3 custom function rebuilt as a prefixed Elsa 4 host function of the same member name:
  `getSettings()` converts to `acme.getSettings()`. A function of a JavaScript library the host configures (spec 1252)
  is such a registration too: when the Elsa 3 host ran a JavaScript text in every engine, add that text as a library
  under a namespace the operator chooses and the bare calls convert to `<namespace>.<name>`. A name two namespaces carry, a name that is also a variable's or
  input's or activity output's generated accessor (the converter cannot tell whether Elsa 3 had a custom function of that name), or a script
  that declares the namespace root is refused with `VF-IMP-002`. A standard JavaScript global, an Elsa 4 built-in or an
  Elsa 3 built-in the converter converts itself, the setters, `getOutputFrom`, the outcome setters, the instance-state helpers, the read
  roots (`variables`, `input`, `activities`, `workflow`, `args`) and the CLR, lodash and moment globals are never
  matched; the byte and stream helpers, `getConfig`, the definition readers
  (`getWorkflowDefinitionId`, `getWorkflowDefinitionVersionId`, `getWorkflowDefinitionVersion`) and `getLastResult` are
  matched like custom functions.
- **When to use:** register each Elsa 3 custom JavaScript function a host rebuilt for Elsa 4 under its Elsa 3 name with a
  namespace prefix; the migration plan records the prefix. There is no opt-in: registering or removing any prefixed host
  function, or a second namespace with the same member name, can change converter output (spec 235's converter revision
  rule).

### `IReusableActivityImportMaterializer` contribution

- **Implementation:** `Elsa3ReusableActivityImportMaterializer`.
- **Purpose:** maps exact planned reusable references to deterministic activity-version ids, creates graph-provider catalog material, and builds no workflow for a reusable: it imports as its activity only (running an activity directly is #6325).
- **Bulk dispatch targets (spec 1242 FR-016):** before converting, it collects the declared inputs of every workflow a selected BulkDispatchWorkflows starts by literal id: from the newest selected version in the same import, else, when the host registers Workflows Runtime's `IWorkflowExecutableSourceReferenceStore` and `IWorkflowExecutableStore` (and a `TimeProvider`), from the input contract of the newest live published executable of that definition in the import's tenant or published without a tenant (spec 1255 FR-004). The import's tenant is the tenant the importer stamps on the imported rows and publishes them under (the access scope's, else the request's), which is the tenant `WorkflowReferencePinSource` pins for when the caller is published. Another tenant's workflow of the same id is never read. Without those stores (a Design-only host) only same-import targets are known, and a bulk dispatch of any other target is refused with `ELS3-ACTIVITY-BULK-DISPATCH-TARGET-UNKNOWN`.

### `IReusableActivityImportBlockedItemAnalyzer` contribution

- **Implementation:** `Elsa3ReusableActivityImportMaterializer`.
- **Purpose:** converts the items left out for a refused reusable, and every reusable they use, in publish order, and returns the left-out items' diagnostics (#6242). A reference to a reusable that converted reads its converted contract. One that did not reads its Elsa 3 inputs, outputs and declared outcomes with `Done`, and an `ELS3-ACTIVITY-GRAPH-OUTCOME-UNMAPPED` on that reference node is left out, since a reusable completes with every outcome its Complete nodes name.

### `IReusableActivityTriggerClassifier` contribution

- **Implementation:** `Elsa3ReusableActivityTriggerClassifier`, registered with `TryAdd` by `Elsa3MappingFeature`.
- **Purpose:** classifies an Elsa 3 activity type by its built-in map entry with the rule conversion uses for the start node (`Elsa3ActivityNormalizer.IsNonTrigger`): a mapped type without a `canStartWorkflow` rule is a non-trigger, an unmapped type is not known.

### `IElsa3ConverterRevision` contribution

- **Implementation:** `Elsa3ConverterRevision`, registered with `TryAdd` by `Elsa3MappingFeature`; `Elsa3ConverterRevision.CurrentRevision` is the converter's revision.
- **Purpose:** numbers imported Elsa 3 versions `{n}.{R}.0` and, above revision 0, gives them identities of their own (spec 235 R-8, #3921), so a host that imported with an earlier converter gets the re-converted versions beside the earlier ones on its next import instead of a store rebuild.
- **Rule:** bump `CurrentRevision` by one in the change that makes the converter emit different Elsa 4 content for the same Elsa 3 input, but only once a converter has been released that hosts may have imported with durably; never for a change whose output is byte-identical. Until then (pre-GA) no host keeps durable imports, the revision stays 0, and rebuilding the store is the upgrade path. Converter changes on an initiative branch do not bump it either: the branch reaches `main` as one change.
