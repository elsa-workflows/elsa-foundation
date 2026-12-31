# `Elsa.Workflows.Design.Validations`

Baseline universal validators for the workflow-design sub-domain. Implements the
`IDraftValidator` contributor interface (from `Elsa.Workflows.Design.Validations.Core`)
and **returns** `ValidationError` entries. The single `ExecuteValidations` handler
(also registered here) aggregates every validator's returned errors onto the
`DraftValidating` event's `Errors` collection; the publishing command reads them back and
surfaces them on `DraftValidated` (create/update) or uses them as the promotion gate (FR-024).
Errors are derived state — recomputed on every mutation and re-derived on demand — and are not
persisted.

Per framework §2.22 — this README documents what the feature registers.

---

## Activation

`WorkflowDesignValidationsFeature : IShellFeature` — named `WorkflowDesignValidations`.
It declares `DependsOn = Events`. Library/test hosts that call `ConfigureServices` directly must
also compose `EventsFeature`; the shared analyzer requires the canonical inline publisher.

## Shared activity data analysis

The feature installs one scoped `IActivityDataSelectionAnalyzer` with `TryAddScoped`. Discovery,
draft diagnostics and headless publication/test-run admission consume the same authority over the
actual canonical candidate. Write order is a separate service: the singleton `IUnorderedVariableWriteAnalyzer`
(spec 266) reads only the structures' `RelateChildren` and `CompletesAfterItsChildren` declarations, and
`ValueFlowValidator` reports its findings as warnings that never block promotion. Providers can contribute their exact closed
body through `IActivityDataSelectionDocumentProjector`; Graph Design ships that cross-domain projection.

Catalog-backed target analysis publishes `InputConstraintsCollecting` inline (Sequential).
The single internal `CollectInputConstraints` handler aggregates
`IActivityInputSourceConstraintProvider` results; the analyzer intersects them with credential and
connection restrictions before returning target/source facts. Decisions contributes its fixed selector
rule. Null contributions add nothing; failures propagate. Metadata discovery writes no state and does
not evaluate a producer or expression. See [EXTENSION_POINTS.md](EXTENSION_POINTS.md) for signatures,
replacement/cardinality rules and source/shape ownership.

The composed `DraftValidating` handler keeps one credential/connection refusal per input and retains
the existing whole-variable validator's rule ID when the shared analyzer reports the same unresolved
reference. Direct analysis/publication still receives its complete admission findings; independent
portable-parameter failures are not collapsed by a blanket path/type deduplication.

## Settings

`WorkflowDesignValidatorOptions` (bound via the feature's `MaxRecursionDepth` and `MemberReads` properties).

- `MaxRecursionDepth` — safety net for the iterative activity-tree walker. Validators that
  recurse through activity-owned structure (required-input, variable-expression
  resolver) stop descending past this depth. Iterative DFS internally, so the .NET call stack
  is never the actual risk — the bound guards against cyclic / malformed Draft data.
- `MemberReads` — default `true`. Whether a binding may read one member of an activity result
  (`ActivityResultMember`), a variable (`VariableMember`), a workflow request member (`WorkflowRequestMember`)
  or a declared input (`InputMember`, which publication lowers to the request member read of that input). While
  it is off the shared analyzer neither offers nor admits any of them (`ActivityData/UnsupportedMemberBinding`,
  also for a focused query with a member path, which then returns no source rather than the whole read), and
  every analysis reports the setting as `MemberReadsEnabled` so a client offers member selection only when it is
  on. So no publication, test run, template compilation, BPMN publication or import can produce an executable that
  carries one. With it on, a read inside a reusable activity's body is published untyped. A variable
  member read names its variable's declaring scope explicitly. Variable, request and input member reads are always published untyped (any writer or caller can supply the value), so an
  explicit conversion on them, or on any member read publication cannot type, is reported as
  `ActivityData/SelectedMemberContractUnknown` before publishing and refused at publication.

  **A missing member fails the run.** Publication checks the member of a typed activity result. It cannot check an
  untyped read, so the engine checks it when the step reads its input. When the value has no such member, the step
  fails with `VF-SEL-001`, which names the member, and never starts. An input that is optional and accepts null reads
  null instead. A name looked up in a list, text, number or Boolean always fails, with `VF-SEL-003`. A null source, a
  null on the way and a null member all read as null, and the input's own null rule applies.

  A step that waits, such as an Event, resumes with the inputs it started with. A While reads its condition before each
  pass, so a member missing by then fails the run.

  Some values leave a member out instead of storing null: a query parameter or header the caller did not send, or a
  .NET property that is not written when null. Picking one of these fails in the same way. To accept its absence,
  bind an optional input that accepts null, or read it in an expression. The HTTP Endpoint's `Request` never holds
  `files` or `form` on the engine; read its `Files` result for uploads.

  **Member names are matched exactly.** Each member segment matches the stored member name exactly, case
  included. A .NET value supplied when a run starts is stored with the same names as an activity result:
  camelCase, or the name its type declares. So `customerId` reads a `CustomerId` property from either source, and
  `CustomerId` finds no member. A `DisplayName` property declared with `[JsonPropertyName("display_name")]` is read as
  `display_name`. JSON keeps the names it was sent with.

  **Upgrade rule.** An executable with a member read cannot be read by a runtime built before member reads
  existed: it reports the payload as corrupt, and without distributed placement the work item is poisoned and
  the run blocked. Where even one such runtime shares the store, set `MemberReads` to `false` until every one of them
  is upgraded. With distributed placement an older member does not claim such an execution; it waits for one that can
  run it.

## Contributor interfaces registered

All of the following implement `IDraftValidator` and are registered via DI
(`services.AddScoped<IDraftValidator, X>()`). Each **returns** its `ValidationError` set from
`Validate(...)`; the single `ExecuteValidations : IEventHandler<DraftValidating>` handler
(registered here) resolves `IEnumerable<IDraftValidator>`, runs each, and adds every returned
error to `event.Errors`. Before any validator runs it walks the tree: a node whose `inputs` or
`outputs` list is missing or null is refused with `{NodeId}/inputs` or `{NodeId}/outputs` ·
`Graph/MalformedArgumentList`, and no validator runs. The publishing command reads `event.Errors` back after dispatch and
surfaces them on `DraftValidated` / uses them as the promotion gate; the errors are not
persisted.

| Validator | Scope | `(Path, Type)` emitted |
|---|---|---|
| `UnknownActivityVersionValidator` | Root + nested (recurses) | `{NodeId}` · `Graph/UnknownActivityVersion` |
| `UnhandledActivityStructureValidator` | Root + nested (recurses) | `{NodeId}` · `Graph/UnhandledActivityStructure` |
| `StartActivityValidator` | Root-level | `$workflow` · `RootActivity/Missing` |
| `VariableUniquenessValidator` | Workflow-scope | `$workflow/variables/{Name}` · `Variables/Uniqueness` |
| `RequiredInputOutputValidator` | Catalog-backed root + nested (recurses) | `{NodeId}/inputs/{ReferenceKey}` · `InputOutput/MissingRequired` |
| `VariableExpressionResolverValidator` | Root + nested (recurses) | `{NodeId}/inputs|outputs/{ReferenceKey}` · `Expressions/UnresolvedVariable` |
| `ValueFlowValidator` | Workflow-scope graph | `$workflow/variables/{Name}` etc. · `ValueFlow/*` (UnavailableProducer, ScopeBoundary, CyclicBackEdge, UnstableCollectionIdentity, VariableReference (spec 1231: a variable-reference input not bound to a declared variable); ConcurrentWrite, DuplicateCaptureTarget (spec 266) and StepWriteOverlapsCapture (spec 1231) are warnings). Step-write checks need the activity catalog (`IActivityDefinitionLookup`); without it they are skipped |
| `CredentialLiteralValidator` | Catalog-backed root + nested (recurses) | `{NodeId}/inputs/{ReferenceKey}` · `Inputs/CredentialLiteral` (reporting only here; see below); for a state with a missing argument list, only `{NodeId}/inputs\|outputs` · `Graph/MalformedArgumentList` (whole tree) |
| `ScriptOutcomeValidator` | Catalog-backed root + nested (recurses); nodes whose `elsa.outcomes` facet names a `scriptInput` with a literal script | `{NodeId}/inputs/{scriptInput}` · `Scripts/UnknownOutcome` (`VF-AUTH-010`, error), `Scripts/ReturnedOutcomeName` (`VF-AUTH-012`, warning), `Scripts/ReservedName` (error) (see below) |

Catalog-consulting validators resolve `ActivityVersionId`s through the scoped, memoizing
`CatalogVersionResolver` (Internal), which translates the version store's throwing Get contract
into a nullable result — see the Faulting note in `EXTENSION_POINTS.md` before writing a new
catalog-consulting validator.

## Script outcome checks (spec 1208)

`ScriptOutcomeValidator` checks the script of an activity that selects outcomes by returning
`complete(result, outcomes)` (the input its `elsa.outcomes` facet names as `scriptInput`, such as `RunJavaScript`'s
`script`): a literal outcome name outside the node's outcome set (`VF-AUTH-010`, FR-015), a top-level returned string
equal to a connected outcome (`VF-AUTH-012`, a warning: a returned value selects nothing, FR-008a) and a declaration of
the reserved name `complete` (FR-007a). The outcome set follows the publish compiler's rule; a set an expression decides
is not checked. Computed names are left to the run-time check (`VF-ACT-006`).

The script is read through `IJavaScriptScriptOutcomeAnalyzer` (`Elsa.Expressions.JavaScript.Core`), which the
JavaScript feature registers, so this project holds no JavaScript parser. The dependency is optional: in a host without
the JavaScript feature the validator returns nothing.

## Suspected secrets

`WorkflowSecretWarningsFeature`, named `WorkflowSecretWarnings`, is a separate, optional feature. It adds one more
`IDraftValidator`, which warns when a workflow appears to hold a secret in plain text: in an activity input (a URL,
header, body or script included), or in the default value of a variable or workflow input. Its findings have type
`Secrets/SuspectedPlainText` and severity `Warning`, so they never block a save or a publication. They name the place
and the kind of secret, never the value.

- **No warning does not prove that a workflow holds no secret.** `SuspectedSecretSearch` recognises secrets by name and
  by format only, and a warning can be a false alarm.
- What the credential-literal rule below refuses gets no warning as well: the value of an input that its activity declares
  a credential, and a map that sets a declared credential key.
- The body of a reusable activity is not checked; draft validation covers workflows.
- To turn the warnings off, leave the feature out of the shell. To use other rules, leave it out and register your own
  `IDraftValidator`.

`SuspectedSecretSearch` is in `Elsa.Workflows.Design.Validations.Core`, because the Elsa 3 migration tool uses it too, for its
[report](../../../../../Elsa3/src/Migration/Tooling/README.md#suspected-secrets).

## The credential-literal rule (spec 188, FR-008, FR-009)

An input the activity declares a credential (`[ActivityInput(IsCredential = true)]`, read from the catalog's
`InputDefinition.IsCredential`) accepts only a secret reference or no binding. A literal, an object, a request for
the declared default, a value read, any expression, and a `Secret` binding whose payload is not a well-formed reference
(`SecretReferencePayload`: an object with a non-blank text `name`, optional text `typeName` and `scope`, and no other
member) are refused with the rule id `Inputs/CredentialLiteral`; an empty or null literal leaves the input unbound and
is accepted, and so does a `Secret` binding with no payload (publication refuses that one). The acceptance predicate is
`CredentialInputBinding.IsAccepted` in `Elsa.Workflows.Design.Core`, and each refusal is a
`CredentialLiteralFinding`: path `{NodeId}/inputs/{ReferenceKey}`, a message that starts with the rule id and names
the input and the activity node, and never the bound value.

An input that holds a map can declare the keys that carry a credential
(`[ActivityInput(CredentialKeys = [...])]`, `InputDefinition.CredentialKeys`), as the request headers of
`SendHttpRequest` do. Every other key is free. The rule refuses a declared key, whatever its value, in a fixed map
(also when Studio stored it as JSON text) and in the text of an expression that writes the key out:
`{ "Authorization": … }`, `{ Authorization: … }`, `append("Authorization", …)` or `headers.Authorization = …`. The message
names the keys and points to the activity's connection. An expression is read as text, not parsed, so that part is a best
effort. It can refuse a name that is no key, as in `const { authorization: token } = …`; write `headers.authorization` instead. Not found when the workflow is saved or published, but refused by `SendHttpRequest` when it runs, are for example:

- a key that an expression puts together, or takes from shorthand (`{ Authorization }`);
- a map that comes from a variable, an input or a result, also when the default of that variable holds the credential.

A credential in the URL, the body or another header is not recognized at all.

The rule runs only in the application layer, never in a persistence store, at these integration points:

| Integration point | Entry points | On a refusal |
|---|---|---|
| Design API admission (`Elsa.Workflows.Design.Api`): Definitions/Add, Drafts/Replace, Versions/Add, Definitions/Submit, Drafts/Promote | draft save, add-version, submit, promote | `CredentialLiteralRefusedException` before the command runs, so nothing is stored (400, errors keyed by path) |
| `WorkflowsVersionReconciler` (`Elsa.Workflows.Design.Reconciliation`), per item, as part of the whole draft validation gate | file-based reconciliation, git import | that item only: nothing is written for it, its claim is dropped, a value-free warning is logged, and the pass goes on |
| `GitWorkflowExporter` (`Elsa.Workflows.Design.Reconciliation.Git`), per version | git export | that version only: no file, commit or tag, a value-free warning, and the pass goes on |
| `ActivityDraftCredentialAdmission` (`Elsa.Activities.Design.Api`), the activities inside a reusable activity's draft, as far as an unfinished draft can be read. An activity upgrade plan rewrites stored drafts without it | create definition, create draft, draft replace, conflict copy, provider migration, fork preview | `ActivityAuthoringException` before the command runs, so nothing is stored (422, `activity.draft.refused`) |
| `RuntimeInputBindingCompiler.CompileAll` (`Elsa.Workflows.Publishing`), per node | publish, publish-on-reconcile, draft test runs | `CredentialLiteralRefusedException`, ahead of `VF-ACT-011`, reported as a compile error (400) |
| `ReusableActivityCollectionImporter` (`Elsa3.Activities.Design.Import`), every node it maps, per apply | Elsa 3 collection import | the whole apply, which is all or nothing: one `CredentialLiteralRefusedException` before the commit, so no workflow or activity is committed (400, the messages in the problem's `detail`); the refusal also deletes the upload the import ledger stored, unless that delete fails (#2357, #2375) |

The Design API callers, the exporter and the importer take the rule's contract, `ICredentialLiteralValidator`
(`Elsa.Workflows.Design.Validations.Core`). A Design API caller admits the incoming or stored state through
`WorkflowStateAdmission.AdmitAsync`, a static helper over the contract (like `DraftValidationGate`) that throws the
refusal and holds no rule of its own. The Elsa 3 importer reads the findings for every node it maps, nested ones
included, and throws one refusal holding all of them; the exporter reads the findings and skips the item. The
reconciler gets the rule through `DraftValidationGate`, with every other draft validator.
Publication calls `CredentialLiteralFinding.Find`, as the default validator does, because it already holds each input's declaration. Draft save blocking on this rule is the one deliberate exception to "draft save records validation
errors without blocking": the exception is the Design API's admission, and `DraftValidating` stays non-blocking for
every validator, this one included.

A state with a node whose `inputs` or `outputs` list is missing or null is not judged: the validator returns only one
`Graph/MalformedArgumentList` finding per such list, at any depth, so every admitting writer refuses the state.

The validator judges only a node whose activity version the catalog holds, down to `MaxRecursionDepth`, as the other
tree-walking validators do, and reaches only the children a registered structure handler projects. A child under a
structure kind with no registered handler is therefore not judged, and publication refuses it only when the parent's
activity declares that structure kind; otherwise the executable compiler compiles the structure opaque, without compiling or
judging the child (the credential-literal contract's Known gaps). The Elsa 3 collection import enumerates the children
its own mapping nests and judges each. A node of an activity that is not installed cannot be judged until publication, which refuses it because it cannot compile it; until then a literal on
it can be stored and exported (the residual of research R7). `UnknownActivityVersionValidator` reports such a node.
Promote judges the draft it reads and passes that draft's `WorkflowDraftStateHash` to the promotion command, which
refuses with a conflict (409) when the draft changed in between, so it promotes exactly what was admitted.

`WorkflowDesignValidations` registers the validator once, as `ICredentialLiteralValidator`. An `IDraftValidator` reports the
host's implementation, so the validation panel shows the same findings and file reconciliation refuses them. `WorkflowsDesignApi`, `JsonWorkflowReconciliation` and `WorkflowsDesignGitReconciliation`
declare `DependsOn` on this feature, and so does `Elsa3ImportJsonActivities`. A host that composes a second
`ICredentialLiteralValidator` does not start: a Prepare-phase shell initializer fails activation with
`MultipleCredentialLiteralValidatorsException`, naming every registration, whatever order they were registered in.

## Tasks registered

No startup-task, recurring-task or scheduled-task registrations. Two Prepare-phase shell initializers
validate the final composition once per shell activation: the `ICredentialLiteralValidator` check and
`DataSelectionAnalyzerCompositionCheck` (exactly one scoped analyzer). Copied shells validate their
own descriptor inventory. Constraint collection runs on target analysis, not on a timer.

## Notes

- **Variable lookup is by `ReferenceKey`, not `Name`** — the id is stable across renames; the
  name is mutable. The variable-expression validator compares
  `ArgumentValue.Value` (the serialised variable id) against `VariableDefinition.ReferenceKey`.
- **Workflow-level required-input/output check** is deliberately a no-op in Unit C. The design
  surface for `WorkflowDefinitionState.Inputs` / `Outputs` carries the `IsRequired` flag (per
  FR-036) but no default value or internal binding to validate against; the actionable
  workflow-level semantic is downstream (Unit D / E). Activity-level coverage is complete.
- **Activity outputs are optional captures.** `OutputDefinition.IsRequired` describes the result
  contract produced by the activity; it does not require every authored node to bind/capture that
  result. The baseline validator therefore checks required activity inputs only.
- **Engine intrinsics do not resolve through the catalog.** Intrinsic nodes are validated by their
  dedicated validators and compiler and are skipped by catalog-consulting validators.
- **Activity-specific validators** ship in their owning activity feature per FR-034 (e.g.
  `Elsa.Http.Activities.Design` ships HTTP validators), NOT here.
- **Graph-specific validators** such as orphan checks belong to the activity feature that owns
  graph semantics, such as a future Flowchart module.

See [`EXTENSION_POINTS.md`](EXTENSION_POINTS.md)
for the `IDraftValidator` contributor interface and the `DraftValidating` / `DraftValidated` event surface (Events section).
