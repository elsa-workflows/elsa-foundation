# Extension points — Workflows.Design.Validations domain

The per-domain catalog (framework §2.22.1) of everything you can implement or override in the draft-validation sub-domain, plus the events it publishes. Anchored at `Elsa.Workflows.Design.Validations` — the composition root where `WorkflowDesignValidationsFeature` wires the aggregating handler `ExecuteValidations` and its baseline validators. Three sections:

- **Overridable contracts**: `ICredentialLiteralValidator`, the scoped `IActivityDataSelectionAnalyzer` authority, the `IUnorderedVariableWriteAnalyzer` (spec 266), the `IScriptVariableRenamePlanner` (spec 1222), the `IScriptBodyWriteAnalyzer` (spec 1231) and the `IStepVariableWriteAnalyzer` (spec 1241).
- **Implementable contributor interfaces** — draft validators, provider-owned analysis projections and input-source restrictions.
- **Events** — validation, input-constraint collection and outcome notification.

A closing note describes the credential-literal admission helper and the rule's exceptions, which are not extension points.

---

## Overridable contracts

The draft-validation *behavior* is contributed (see below); the validation *outcome* is derived state, recomputed in-lock on every create/update mutation and re-derived by the promotion gate. It is not persisted, so there is no read-model abstraction or storage seam to override.

### `IActivityDataSelectionAnalyzer` *(Core — `Elsa.Workflows.Design.Validations.Core`)*

- **Kind/signature:** one scoped replacement authority; `ValueTask<ActivityDataSelectionAnalysis> AnalyzeAsync(ActivityDataSelectionDocument document, ActivityDataSelectionTarget? target = null, ActivityDataSelectionQuery? query = null, CancellationToken cancellationToken = default)`.
- **Default/registration:** `ActivityDataSelectionAnalyzer`, installed with `TryAddScoped`. A host may replace that one scoped registration. `DataSelectionAnalyzerCompositionCheck` rejects missing, duplicate or non-scoped authority at shell Prepare; copied shells inspect their own final registrations.
- **Consumers:** `ValueFlowValidator`, authorized Workflow/Activity Design metadata coordinators, the existing expression-symbol adapter, and mandatory workflow/template/source-owned publication and test-run admission. Resource owners authorize the actual candidate/catalog before analysis; the analyzer reads no HTTP authority and creates no draft, runtime value or persistence write.
- **Malformed argument lists:** a node whose `inputs` or `outputs` list is missing or null is refused with `Graph/MalformedArgumentList` at `{NodeId}/inputs` or `{NodeId}/outputs`, the same finding the draft validation gate reports.
- **Facts:** structure handlers retain control-flow ownership. Serialized shapes come through Activity Design Core's `IActivitySerializedShapeSource`; multiple matching owners fail closed. A browsed activity result carries the complete scope-free `ActivityResult` binding only where publication admits it unchanged; one decision serves both. The admission rule is stated in the [binding contract](../../../../../../specs/1215-activity-data-selection/contracts/binding-contract.md#1-authored-wire) and the reason codes in the [authoring contract](../../../../../../specs/1215-activity-data-selection/contracts/authoring-contract.md#source-identity-members-and-compatibility). No scope is ever invented, and a supplied scope is echoed. `ActivityResultSource` separately supplies the established portable-expression identity. A `Declared` source shape (advisory declared-type members) is answered as the unbound Unknown shape without members unless the server-only `ActivityDataSelectionQuery.IncludeDeclaredMembers` opts in; only the expression authoring context does. Opted-in `Declared` members use a member budget of their own, so they never truncate proven shapes, and stay `Declared` when truncated.
- **Member reads:** only while `WorkflowDesignValidatorOptions.MemberReads` is on (the default), an `ActivityResultMember` read is offered and admitted by the same decision as the scope-free whole read of the same result, then typed from the producer's serialized shape: a member the shape proves undeclared is `ActivityData/UnknownMember`, one looked up in a value without members `ActivityData/MemberParentNotObject`; any other uncertain shape is admitted as not known. An `ActivityResultMember`, `VariableMember`, `WorkflowRequestMember` or `InputMember` read is `ActivityData/ProtectedSource` when the source's serialized shape marks the member, or a value that holds it, sensitive or a credential, as it is for expression insertion. An input declared sensitive or an output its author marked sensitive does not refuse member reads, and a legacy dotted request `path` is not checked. A focused query with a member path returns the member binding with the exact segments. A scope on the read is `ActivityData/InvalidSource`, a malformed or oversized path `ActivityData/InvalidMemberPath`. Whole-document analysis returns `ActivityDataSelectionAnalysis.MemberReads`, one entry per admitted read, which publication uses to pin the selected member's contract; a result member read the whole-read rules refuse is not typed, so it reports one finding. A `VariableMember` read (explicit `declaringScopeId` required) is offered and admitted exactly as the whole `Variable` read, with the same codes, and is never typed. A `WorkflowRequestMember` read (`memberKey`; a legacy `path` is `ActivityData/InvalidSource`) is admitted exactly as the whole `WorkflowRequest` read, only declared boundary inputs included, and an `InputMember` read (`referenceKey`) exactly as the whole `Input` read; neither is typed. A focused query with a member path offers the member read of the focused source: at a workflow boundary a request or input source offers `WorkflowRequestMember` keyed by the input's name, in a reusable body an input source offers `InputMember`. A member path is never answered with the whole read: while member reads are off a focused query with one reports `ActivityData/UnsupportedMemberBinding` and returns no source (an expression-parameter query included: only its whole value is offered, and that shape still describes its members), and on a focused source with no member read (a scoped result read, a legacy dotted request read) it is `ActivityData/InvalidSource`, in either setting. Every analysis carries `ActivityDataSelectionAnalysis.MemberReadsEnabled`, the setting the analysis ran under, so a client can tell whether member selection is offered. An explicit, non-Auto conversion on a member read whose member is not typed is `ActivityData/SelectedMemberContractUnknown`. Member paths are read by `ActivityDataMemberPath`, role names are `ActivityDataReadRoles`, and "exactly one declared input with this reference key" is `DeclaredInputIndex` (all Core), shared with publication.
- **Compiled boundaries:** Publishing supplies `ActivityDataSelectionDocument.CompiledBoundaryInputs` only for exact resolved closed invocations. Each immutable entry is the complete selected authored/default input set, including an empty set; those invocation nodes are opaque to ignored caller structures. The analyzer rejects malformed, unknown, ambiguous, intrinsic or child-bearing entries and never invokes structure writers. Ancestor ordering and variable visibility keep their existing owners. This server-only init property is ignored by JSON; the existing constructor and deconstruction stay unchanged. This Core project has not opted into domain-wide PublicAPI baselining; the additive contract is pinned by owning compatibility tests.
- **Composition:** `WorkflowDesignValidations` depends on `Events`. The required `IInlineEventPublisher` dispatches constraint collection through the canonical Sequential pipeline; missing publisher is a composition failure, not permission to ignore contributors.

### `IUnorderedVariableWriteAnalyzer` *(Core — `Elsa.Workflows.Design.Validations.Core`)*

- **Kind/signature:** one singleton replacement; `UnorderedVariableWriteAnalysis Analyze(ActivityNode root, IActivityStructureService structures, bool includeIntrinsics, CancellationToken cancellationToken = default)`, and (spec 1231) `Analyze(ActivityNode root, IActivityStructureService structures, bool includeIntrinsics, StepVariableWriteFacts stepWrites, CancellationToken cancellationToken = default)`, whose default interface body ignores `stepWrites` and calls the first. A replacement that does not override the step-aware overload reports no step-write findings.
- **Default/registration:** internal `UnorderedVariableWriteAnalyzer`, installed with `TryAddSingleton`. A single-implementation replacement contract (framework §2.6.2): `DataSelectionAnalyzerCompositionCheck` fails shell Prepare unless exactly one singleton is composed. Singleton because the singleton graph provider consumes it.
- **Behaviour (spec 266):** reports, per variable, every node whose declared write (an output capture and, with `includeIntrinsics`, a Set, Merge or Reduce intrinsic) has no order fixed by the definition, plus duplicate capture targets on one node. The step-aware overload also counts step writers (spec 1231 FR-028): `StepVariableWriteFacts` holds, per node, its `StepVariableWriters` (the `StepVariableWriteTarget`s of its writable variable references and of a script body's may-write set, and whether it may write every visible variable, as a script with a computed or opaque write does; an analyzed script body, not the engine script activity's type-level marker, decides that); such a node counts as writing each variable visible to it: those the definition writes, the workflow variables, and the variables its enclosing containers declare. All ordering knowledge comes from `IActivityStructureHandler.RelateChildren` and `CompletesAfterItsChildren`; it knows no structure kind. Findings carry the author-facing message.
- **Consumers:** `ValueFlowValidator` (`ValueFlow/ConcurrentWrite` and `ValueFlow/DuplicateCaptureTarget`, severity `Warning`; it calls the step-aware overload with the facts `StepVariableWriteValidation` derives from the activity catalog) and Graph Design's `GraphActivityProvider` (draft validation and compilation warnings), which `GraphActivitiesDesignFeature` composes with the required analyzer. The graph provider calls the step-aware overload too, with the facts `IStepVariableWriteAnalyzer` derives for the body (spec 1241).

### `IActivityBindingConversionPreviewer` *(Core — `Elsa.Workflows.Design.Validations.Core`)*

The optional scoped Publishing implementation resolves a selected whole activity result against the consuming input's type and authored mode through `ValueConversionPlanResolver`. Draft validators use rejections for input findings. A target-only activity-data query with `previewBindingConversion: true` receives the operation or refusal for the snapshot's stored binding. Design-only hosts omit the preview by default. Shell preparation requires at most one scoped registration. Publishing registers the default and checks that exactly one implementation is present at startup.

### `ICredentialLiteralValidator` *(Core, `Elsa.Workflows.Design.Validations.Core`)*
- **Kind:** Validator (returns findings), a single-implementation **replacement contract** (framework §2.6.2), declared by `[CredentialLiteralValidatorReplacementContract]`.
- **Signature:** `ValueTask<IReadOnlyList<ValidationError>> Validate(WorkflowDefinitionState state, CancellationToken cancellationToken);`
- **Returns** one `CredentialLiteralFinding` per binding the rule refuses (spec 188, FR-008): a literal, object, default request, value read, expression, or `Secret` binding whose bound payload is not a well-formed `SecretReferencePayload`, on an input the activity declares a credential, and an entry of a map under one of the input's `CredentialKeys`. Path `{NodeId}/inputs/{ReferenceKey}`, type `Inputs/CredentialLiteral`, a message that starts with the rule id and never carries the bound value. A connection input that carries anything but a Connection reference returns one `ConnectionLiteralFinding`. A node whose activity version the catalog does not hold returns no finding. A state with a missing or null argument list returns only the malformed-list findings (see **Malformed argument lists** below).
- **Default:** `CredentialLiteralValidator` (this feature), which applies `CredentialLiteralFinding.Find` to every catalog-backed node, root and nested (the children a registered structure handler projects), down to `MaxRecursionDepth`.
- **Malformed argument lists:** an implementation cannot check a node whose `inputs` or `outputs` list is missing or null, so it fails closed: it returns one `Graph/MalformedArgumentList` finding per such list (`{NodeId}/inputs` or `{NodeId}/outputs`) and nothing else, and an admitting writer refuses the state.
- **Register:** `WorkflowDesignValidations` registers the default. To replace it, swap the one registration after the feature has registered: `services.Replace(ServiceDescriptor.Scoped<ICredentialLiteralValidator, MyValidator>())`. The validation panel and file reconciliation then use the replacement too: `CredentialLiteralDraftValidator` reports whichever implementation the host composes. A plain additional registration (`services.AddScoped<ICredentialLiteralValidator, MyValidator>()`, before or after the feature) leaves two, and the host does not start: a Prepare-phase shell initializer fails activation with `MultipleCredentialLiteralValidatorsException`, naming every registration, in either registration order (`ValidationsFeatureRegistrationTests` pins both).
- **Consumed by:** the application-layer writers of workflow state the architecture suite's coverage guard knows of, each taking it as a constructor dependency: every constructor outside the design persistence project that takes a design command writing workflow state (the six Design API callers; `WorkflowsVersionReconciler` runs the whole draft validation gate instead, which includes this rule), every `IGitWorkflowExporter` implementation, the Elsa 3 collection import's `ReusableActivityCollectionImporter`, and `ActivityDraftCredentialAdmission` for drafts of reusable activities (outside that guard). The guard (`ArchitectureGuardTests`, `Every_*` tests in `ArchitectureGuardTests.CredentialLiteralAdmission.cs`) fails when a new caller takes such a command or the Elsa 3 import's commit port without it, and when a command contract is left unclassified. A Design API caller refuses its whole request through `WorkflowStateAdmission.AdmitAsync`; the Elsa 3 import reads the findings for every node it maps, nested ones included, and refuses the whole apply with one `CredentialLiteralRefusedException`; the exporter reads the findings and skips the item. Publication does not consume it: the compiler applies `CredentialLiteralFinding.Find` itself.

---

### `IScriptVariableRenamePlanner` *(Core — `Elsa.Workflows.Design.Core`)*

- **Kind:** replacement contract, exactly one per host. `ScriptVariableRenamePlanner` is the default, registered with
  `TryAddScoped` by this feature, so a host's own scoped registration made earlier replaces it; a second registration
  fails the shell at start (`DataSelectionAnalyzerCompositionCheck`), so none wins silently.
- **Contract:** `PlanAsync(state, scopeId, referenceKey, newName, scriptInputKeyOf)` returns the script edits that keep
  each resolvable literal read on a renamed variable and the references it cannot safely update (spec 1222 FR-021,
  FR-022). It never changes the draft or a published version. A state with a node whose `inputs` or `outputs` list is
  missing or null is refused with an `ArgumentException` naming `{NodeId}/inputs` or `{NodeId}/outputs`, before scopes
  are resolved; the endpoint answers it as a bad request.
- **Consumer:** the Design API endpoint `POST design/workflows/scoped-variables/rename-plan`.

### `IScriptBodyWriteAnalyzer` *(Core — `Elsa.Workflows.Design.Core`)*

- **Kind:** replacement contract, exactly one per host. `ScriptBodyWriteAnalyzer` is the default, registered with
  `TryAddScoped` by this feature, so a host's own scoped registration made earlier replaces it; a second registration
  fails the shell at start (`DataSelectionAnalyzerCompositionCheck`), so none wins silently.
- **Contract:** `AnalyzeAsync(state, nodeId, scriptInputKeyOf)` returns the variables a script activity's literal body
  may write, resolved as publication pins them, or that it may write every visible variable (a computed or opaque
  write); null for a node without a literal script body (spec 1231 FR-019, FR-020a, FR-036).
- **Consumer:** the Design API endpoint `POST design/workflows/scoped-variables/analyze`, which returns it as
  `scriptWrites` for the selected node; Studio shows it as the node's may-write set. Before it resolves any scope or
  calls the analyzer, the endpoint refuses a posted state with a node whose `inputs` or `outputs` list is missing or
  null, at any depth, with a 400 whose message is `{NodeId}/inputs|outputs: Graph/MalformedArgumentList: ...`
  (iteration scopes read a loop's inputs, so the list would otherwise throw unnamed).
- **Override when:** a host's Studio should show a different may-write set for script nodes, for example one from
  another script language's analysis. It changes only that display: publication and draft validation resolve the
  may-write set from `ScriptVariableReadResolver` and `ScriptVariableReadPlan.MayWrite()` themselves, so a replacement
  that disagrees with them shows a set the concurrent-write warning and the pinned `runtime.mayWriteVariables` do not
  use.

### `IStepVariableWriteAnalyzer` *(Core — `Elsa.Workflows.Design.Validations.Core`)*

- **Kind:** replacement contract, exactly one per host. `StepVariableWriteAnalyzer` is the default, registered with
  `TryAddScoped` by this feature (it reads the scoped activity catalog); a missing or second registration fails the
  shell at start (`DataSelectionAnalyzerCompositionCheck`).
- **Contract:** `AnalyzeAsync(root, rootVariables)` checks the step writes of a body that is not a workflow draft, as
  workflow draft validation checks a draft's (spec 1241 FR-009): variable references that are unbound, undeclared, not a
  variable or of another type (`ValueFlow/VariableReference`), a step write that overlaps the node's own capture
  (`ValueFlow/StepWriteOverlapsCapture`, a warning), a script body's refused literal write
  (`Scripts/RefusedVariableWrite`) and its write by a computed name (`Scripts/ComputedVariableWrite`, a warning). It returns the step writers (`StepVariableWriteFacts`) the concurrent-write rule
  counts. The default delegates to the same checks `ValueFlowValidator` runs.
- **Consumer:** `GraphActivityProvider` (Activities.Graph.Design), in a reusable activity's draft validation and
  compilation, through its service scope factory; only a provider built directly without one checks the body's captures only. It leaves the workflow-state findings (`VF-STATE-*`) to placement.
- **Override when:** a host validates step writes differently; a replacement that disagrees with workflow draft
  validation makes a graph body and a workflow with the same body report differently.


## Implementable contributor interfaces

### `IActivityDataSelectionDocumentProjector` *(Core — `Elsa.Workflows.Design.Validations.Core`)*

- **Signature:** `ValueTask<ActivityDataSelectionDocument?> TryProjectAsync(ActivityProviderManifest manifest, ActivityContract contract, string resourceId, string contractRevision, CancellationToken cancellationToken = default)`; the contract argument is the Activities Design Core public contract.
- **Registration/ownership:** provider features contribute implementations through DI. Null means another provider/schema owns the manifest; exactly one matching projection is permitted. Malformed owned content fails instead of disappearing as unsupported. The coordinator passes the actual resource/revision after authorization; projection performs no store reads or synthetic workflow-draft creation.
- **Known implementation:** `GraphActivityProvider`, singleton contribution from `Elsa.Activities.Graph.Design` *(cross-domain)*. It projects its closed graph body/public contract/variables and does not capture the scoped analyzer. Activity Design API and `ActivityTemplateCompiler` consume the contribution from their own scope.

### `IActivityInputSourceConstraintProvider` *(Core — `Elsa.Workflows.Design.Validations.Core`)*

- **Signature:** `ValueTask<ActivityDataInputConstraint?> GetConstraintAsync(IActivityDefinitionVersion activityVersion, string inputKey, CancellationToken cancellationToken = default)`.
- **Registration:** additive scoped contributors, normally `services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityInputSourceConstraintProvider, MyProvider>())`; null adds no restriction. These are metadata contributions for an owner-resolved version/input, not a UI hint, grant or executable binding.
- **Aggregation:** the single `CollectInputConstraints : IEventHandler<InputConstraintsCollecting>` awaits each registered provider and fills the event's get-only collection. The analyzer publishes inline, awaits contributions, and intersects them with existing credential/connection restrictions; no contribution can weaken another. Exceptions propagate and prevent a successful analysis/admission.
- **Known implementation:** `DecisionInputSourceConstraintProvider`, from `Elsa.Decisions.Workflows` *(cross-domain)*. It exposes the literal-at-publication Decision selector restriction; `DecisionPinSource` remains the final publication authority. Ordinary decision inputs are unrestricted by that contribution.

### `IDraftValidator` *(Core — `Elsa.Workflows.Design.Validations.Core`)*
- **Kind:** Validator (action-named contributor — inspects and **returns** findings).
- **Signature:** `ValueTask<IEnumerable<ValidationError>> Validate(IWorkflowDefinitionDraft draft, CancellationToken cancellationToken);`
- **Returns** the validation errors it found (empty when valid); it never mutates the event.
- **Register:** `services.AddScoped<IDraftValidator, MyValidator>()`.
- **Aggregated by:** the single `ExecuteValidations : IEventHandler<DraftValidating>` (this feature), which injects `IEnumerable<IDraftValidator>` and aggregates every implementation's errors onto the event's `Errors` collection.
- **Adding one does not replace the others:** all registered validators run (unless an argument list is malformed, see below). This is the *extend* path, not the *override* path.
- **Malformed argument lists:** before any validator runs, `ExecuteValidations` walks the whole tree (at any depth). When a node's `inputs` or `outputs` list is missing or null it reports one `Graph/MalformedArgumentList` per list at `{NodeId}/inputs` or `{NodeId}/outputs` and runs no validator, so a validator can rely on non-null argument lists.
- **Faulting:** an exception escaping `Validate` propagates and faults the whole validation gate (fail-closed). In particular, `IActivityDefinitionLookup.GetVersion` **throws** `EntityNotFoundException` on a missing id — it never returns null. Catalog-consulting validators should resolve versions via `CatalogVersionResolver` (scoped; memoizes per pass and short-circuits blank ids), or call the nullable `IActivityDefinitionLookup.FindVersion` directly (null = absent); either way **skip** unresolvable nodes — the `Graph/UnknownActivityVersion` report is owned by `UnknownActivityVersionValidator`, so skipping neither hides the problem nor double-reports it. Do **not** call `GetVersion` from a validator: a missing id there faults the gate with an opaque, node-anonymous exception.

**Known implementations (shipped):**
- `Elsa.Workflows.Design.Validations` — `UnknownActivityVersionValidator` *(intra-domain — default)*
- `Elsa.Workflows.Design.Validations` — `StartActivityValidator` *(intra-domain — default)*
- `Elsa.Workflows.Design.Validations` — `VariableUniquenessValidator` *(intra-domain — default)*
- `Elsa.Workflows.Design.Validations` — `RequiredInputOutputValidator` *(intra-domain — default)*
- `Elsa.Workflows.Design.Validations` — `VariableExpressionResolverValidator` *(intra-domain — default)*
- `Elsa.Workflows.Design.Validations`: `CredentialLiteralValidator` *(intra-domain default; reports the credential-literal findings on the validation panel; the rule is enforced through `ICredentialLiteralValidator` by the writers listed under that contract, not by this registration)*
- `Elsa.Workflows.Design.Validations`: `ScriptOutcomeValidator` *(intra-domain default; spec 1208 script outcome checks `Scripts/UnknownOutcome` (VF-AUTH-010), `Scripts/ReturnedOutcomeName` (VF-AUTH-012, warning) and `Scripts/ReservedName`; consumes the optional `IJavaScriptScriptOutcomeAnalyzer` from `Elsa.Expressions.JavaScript.Core`, and checks nothing without it)*
- `Elsa.Workflows.Design.Validations`: `ScriptVariableReadValidator` *(intra-domain default; spec 1222 script variable reads: `Scripts/UnresolvedVariableRead` (VF-READ-002), `Scripts/ComputedVariableRead` (VF-READ-004, warning); consumes `ScriptVariableReadResolver`, which reads the registered `IScriptVariableReadAnalyzer`s, and checks nothing without one)*
- `Elsa.Workflows.Design.Validations`: `SuspectedSecretWarnings`, contributed by the optional feature `WorkflowSecretWarnings` *(intra-domain; `Secrets/SuspectedPlainText`, warning: a value that appears to hold a secret in plain text; leave the feature out to turn it off or to register your own rules)*
- Activity feature validators *(cross-domain — each activity feature ships its own `IDraftValidator` per FR-034)*
- `Elsa.Activities.Bpmn.Design`: scoped `BpmnScopeViewSourceValidator` and `BpmnDocumentAdmissionValidator`, contributed idempotently by `ActivitiesBpmnDesignFeature` *(cross-domain)*. The first rejects transient scope views in physical source positions and validates schema-2 native ownership without widening lexical projection. The second returns `Bpmn/ExecutionCapability` errors while complete drafts remain saveable; schema-2 and scope-view compilation stay closed. Exact structure kind/schema matching keeps these contributions separate from schema-1 execution and result-order proof. Malformed source JSON/XML crosses the feature boundary as BPMN Core `BpmnDocumentSourceException`, retaining its original parser cause and node/process or view/scope identifiers; explicit structural refusals still fail the write gate.
- `Elsa.Activities.DispatchWorkflow.Design`: scoped `BulkDispatchSlotValidator`, contributed by `DispatchWorkflowDesignFeature` *(cross-domain; spec 1242 `BulkDispatch/DispatchSlot`: a bulk dispatch's `Dispatch` slot must hold one `DispatchWorkflow`)*
- `Elsa.Activities.DispatchWorkflow.Design`: scoped `DispatchComputedTargetValidator`, contributed by `DispatchWorkflowDesignFeature` *(cross-domain; spec 1255 `DispatchWorkflow/ComputedTarget`, warning: a `DispatchWorkflow` whose `WorkflowDefinitionId` is an expression chooses its workflow when the step runs)*
- Graph-specific validators such as orphan checks belong to the activity feature that owns graph semantics, such as a future Flowchart module.

---

## Events

All events are `IEvent` (framework §2.6.1); their **delivery strategy** (§2.6.6) determines whether the publisher reads contributions back.

Every `IEvent` type in `Elsa.Workflows.Design.Validations.Core` has a `### <EventClassName>` heading in this section, and every such heading names one; review keeps the two in step.

### InputConstraintsCollecting

**Semantic/payload.** Metadata contribution phase for one actual catalog-backed target: `ActivityVersion : IActivityDefinitionVersion`, `InputKey : string`, and get-only `Constraints : ICollection<ActivityDataInputConstraint>`. It contains neither bound business values nor authorization claims.

**Publication/delivery.** `ActivityDataSelectionAnalyzer.Target` publishes through required `IInlineEventPublisher` (canonical Sequential) before reading/intersecting constraints. Target facts are cached within one analysis, so a target collects once per pass; intrinsics without a catalog version do not publish this event.

**Expected handler/contributors.** Exactly one aggregating handler, internal `CollectInputConstraints`, registered idempotently by `WorkflowDesignValidationsFeature`. Modules implement `IActivityInputSourceConstraintProvider`, not separate collecting-event handlers. Provider calls are awaited in DI order; intersection grants no priority, and a failure propagates without shielding. This phase performs no save or publication write.

**Sequential / contribution** (§2.6.6) — `DraftValidating`. The gate. Features implement `IDraftValidator` and return their errors; the single `ExecuteValidations` handler aggregates them onto the event's `Errors` collection. The publishing command publishes it Sequential, awaits dispatch, and reads collected errors back.

### DraftValidating

**Semantic.** Mutation gate. The post-mutation Draft snapshot is presented for validation BEFORE the state is persisted. Validators implement `IDraftValidator` and **return** their errors; `ExecuteValidations` aggregates them onto `event.Errors`. The publishing command reads `event.Errors` back after dispatch and surfaces them on `DraftValidated` (create/update) or uses them as the promotion gate (FR-024). Errors are derived state, not persisted.

**Payload.**
- `Draft : IWorkflowDefinitionDraft` — the post-mutation Draft.
- `Errors : ICollection<ValidationError>` — the directly-accessible collection `ExecuteValidations` writes into.

**Contributor interface.** `IDraftValidator` (above) — implement + register to add a validator.

**Delivery strategy.** Sequential — the publisher must read contributions back.

**Publication site.** Wherever a draft's errors are derived (`DraftValidationGate`); on create, clone and update, inside the per-Draft lock and before the write commits.

**Expected handler.** Exactly one `IEventHandler<DraftValidating>`: `ExecuteValidations` (this feature).

**Ordering guarantees.** Validators run in DI-resolution order (no guaranteed inter-validator ordering). A validator that throws fails the publish, and with it a write (Sequential ships no exception-shielding per §2.6.6).

**Background / notification** (§2.6.6) — `DraftValidated`. Outcome notification published after the mutation is persisted.

### DraftValidated

**Semantic.** The validation pass completed and carries the derived errors (or empty set). Past-tense counterpart to `DraftValidating`. Audit, UI push (SignalR), telemetry react.

**Payload.**
- `Draft : IWorkflowDefinitionDraft` — the same post-mutation Draft snapshot validators saw.
- `Errors : IReadOnlyList<ValidationError>` — the derived error set (may be empty).
- `HasErrors : bool` — derived convenience accessor.

**Delivery strategy.** Background — fired after the transition is persisted; subscribers must not break the publisher.

**Publication site.** `ICreateDraftCommand`, `ICloneDraftFromVersionCommand` and `IUpdateDraftCommand`, after the write is committed and before the per-Draft lock is released.

**Ordering guarantees.** FIFO at enqueue. A subscriber exception is caught + logged; it never breaks the publisher.

---

## The credential-literal admission helper and exceptions

Not extension points: nothing here can be registered, replaced or contributed.

- `ActivityArgumentLists` *(Core, `Elsa.Workflows.Design.Validations.Core`)*: the one rule for a node whose `inputs` or `outputs` list is missing or null. `Refusals(root, structures)` walks the whole tree and returns one `Graph/MalformedArgumentList` `ValidationError` per such list at `{NodeId}/inputs` or `{NodeId}/outputs`; `Describe` renders one as the bad-request message `{path}: {message}`. Every reader of draft state that did not pass the gate refuses through it before reading the lists: the draft validation gate, credential admission, data selection, the rename planner, the scoped-variable analysis endpoint and the workflow draft test runs (Publishing API). It holds the rule; nothing can replace it.
- `WorkflowStateAdmission` *(Core, `Elsa.Workflows.Design.Validations.Core`)*: a static helper over `ICredentialLiteralValidator`, like `DraftValidationGate`. `Task AdmitAsync(this ICredentialLiteralValidator validator, WorkflowDefinitionState state, CancellationToken cancellationToken)` throws `CredentialLiteralRefusedException` when the validator returns a finding; a caller calls it before its write, so a refused state is not stored. It holds no rule of its own.
- `CredentialLiteralRefusedException` *(Core, `Elsa.Workflows.Design.Validations.Core.Exceptions`)*: an `ArgumentException` carrying `Findings`; its message joins the findings' messages. The Design API maps it to 400 with `errors` keyed by each finding's path; publication reports it as a compile error (400); the Elsa 3 import answers 400 with the messages in `detail`. Admission also throws it, with one `Graph/MalformedArgumentList` finding per list, for a state whose node has a missing or null argument list.
- `MultipleCredentialLiteralValidatorsException` *(Core, `Elsa.Workflows.Design.Validations.Core.Exceptions`)*: the startup diagnostic for a host that composes more than one `ICredentialLiteralValidator`. It fails shell activation and names every registration in `Implementations` (implementation type, registered instance's type, or "a factory registration").

---

## Cross-references

- Design persistence provider (EF Core stores + commands): [`Elsa.Workflows.Design.Persistence.EntityFrameworkCore/EXTENSION_POINTS.md`](../../Persistence/EntityFrameworkCore/EXTENSION_POINTS.md).
- Repo-wide index: [`../../../../../../EXTENSION_POINTS.md`](../../../../../../EXTENSION_POINTS.md).
- Constitutional basis: §2.6.1 + §2.6.6 + §2.22.1 + §2.24.2.
