# Extension points — activity graph Design provider

This project owns the Design-time provider for reusable activity graphs. The design record is [spec 221](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/221-reusable-activity-definitions/spec.md) and its [provider/runtime contract](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/221-reusable-activity-definitions/contracts/provider-runtime-seams.md).

## Registration inventory

| Contribution | Stable identity | Registration | Status |
|---|---|---|---|
| Activity graph Design provider | `elsa.activity-graph` | `GraphActivitiesDesignFeature` registers one `GraphActivityProvider` and exposes the same instance through `IActivityProvider`, `IActivityTemplateProviderCompiler`, and `IActivityTemplateDependencyDiscoverer` | Implemented |
| Provider reference rewriting | `elsa.activity-graph` | `GraphActivitiesDesignFeature` registers `GraphActivityProviderReferenceRewriter : IActivityProviderReferenceRewriter` | Implemented |
| Provider manifest schemas | `1`, `2` | `ActivityGraphManifest` parsing and canonical serialization; schema 2 adds `outcomeMappings` (spec 138) and accepts `Complete` nodes (spec 237) | Implemented |
| Complete-outside-graph draft rule | `Graph/CompleteOutsideGraph` | `GraphActivitiesDesignFeature` registers `CompleteOutsideGraphDraftValidator : IDraftValidator` (scoped) | Implemented |
| Canonical analysis projection | exact provider manifest/public contract | The same singleton `GraphActivityProvider` is exposed as `IActivityDataSelectionDocumentProjector`; the scoped coordinator owns analysis | Implemented |
| Runtime boundary contract | `elsa.graph-activity` / `1` | Pinned `RuntimeActivityDescriptor` and value-flow `ActivityContract` | Implemented |
| Closed value scope (spec 265) | compiler fingerprint `elsa.activity-graph/compiler/3.0.0` | The boundary descriptor carries `scopeModel: "closed"` and `variables[]` (`referenceKey`, `name`, `type`, `storageDriverKey`). Publishing's `ActivityTemplatePlacer` reads both to remap body references to the placement, compile body captures into graph variables, and mark the boundary `runtime.activityExecutionScope = closed`. Body occurrences carry their authored `outputs` in `ActivityTemplateOccurrenceCompilation.OutputBindings`. | Implemented |
| Set Output | compiler fingerprint `elsa.activity-graph/compiler/5.7.0`, runtime consumer `intrinsic/2` | A local Set Output node binds to the enclosing contract by name. Its stable reference key, type and storage driver are pinned at publication. The runtime writes the value to the nearest graph invocation and returns it in the completion result. | Implemented |
| Portable output arguments | Pinned output mapping | Portable output mappings that explicitly select stable keys carry `{ source, inputBinding: "referenceKey" }` as their value. Text-only mappings retain name-based bindings, including when republished. | Implemented |
| Native body-local assignment | compiler fingerprint `elsa.activity-graph/compiler/5.7.0`, `IActivityTemplateInputBindingCompiler.CompileGraphIntrinsicInputs`, `CompileGraphVariables` and `PinAssignmentSourceConversion` | Exact ordinary Set may target one declared enclosing native-container variable below the closed graph boundary. The selected declaration owns its type, its value compiles under the same declared intrinsic policy as native Set, and typed sources use the normal pinned assignment conversion; Publishing compiles retained local declarations with the same canonical literal-default/storage policy as workflows. External, sibling and missing targets refuse; a target among the graph's own variables is the graph-variable Set row below. Original-template local scope checks require the actual authored ancestry and matching canonical occurrence declarations; placement then validates the reconstructed tree. Staged intrinsic result reads require the successfully analyzed original source and exact immutable producer template; direct reads and named expression parameters retain their original identities and refuse changed material. The reserved legacy graph scope names the graph's own variables, never a native assignment owner. Merge and Reduce remain unsupported. | Implemented |
| Graph-variable Set, Correlate and Set Name (spec 1244) | compiler fingerprint `elsa.activity-graph/compiler/5.7.0`, runtime consumer `intrinsic/1` | A body Set may target one of the graph's own variables (scope `workflow` or legacy `activity-graph`); placement remaps it to the placed boundary, and at run time the engine writes the boundary's own variable and nothing above it. Correlate (`elsa.intrinsic.set-correlation-id@1`) and Set Name (`elsa.intrinsic.set-instance-name@1`) compile as local intrinsic nodes and change the running workflow's correlation ID and instance name. Finish, Merge, Reduce, Return and Control stay refused (`activity.graph.intrinsic-unsupported`). | Implemented |
| JSON and collection variable initial values (#3190) | compiler fingerprint `elsa.activity-graph/compiler/5.7.0`, `activity.graph.variable.initial-value-invalid` | An `Object` or `System.Text.Json.JsonElement` graph variable whose initial value is JSON text under the `Object` syntax (what Studio's JSON editor saves) compiles to the structured value in the boundary descriptor's `variables[]`, as workflow publication does. A collection variable with JSON array text under the `Literal` syntax compiles to an array. Invalid JSON or a non-array collection default refuses at `/variables/{index}/initialValue`. | Implemented |
| Body reference refusals (spec 265) | `activity.graph.body-input-unknown`, `-variable-unknown`, `-variable-scope-invisible`, `-producer-unknown`, `-capture-target-unknown`, `-capture-type-incompatible` | `GraphActivityProvider.ValidateAsync` and `CompileAsync` (`GraphBodyReferenceValidator`); the producer projection and capture type checks need resolved dependencies, so they run at compile only. See [values inside a graph body](../../../../../docs/reference/activity-definition-authoring-composition.md#values-inside-a-graph-body). | Implemented |
| Unordered-write warnings (spec 266) | `activity.graph.unordered-variable-write`, `activity.graph.duplicate-capture-target` (severity Warning) | `GraphActivityProvider.ValidateAsync` and `CompileAsync` run the `IUnorderedVariableWriteAnalyzer` (Workflows.Design.Validations), which `GraphActivitiesDesignFeature` requires; only a provider built directly with the earlier three-argument constructor has none and reports no write-order warning, over the body's captures into graph variables and, since spec 1241, its step writers; compilation still succeeds. See [variable write order](../../../../../docs/reference/variable-write-order.md). | Implemented |
| Body step-write checks (spec 1241) | `activity.graph.variable-reference`, `activity.graph.script-write` (Error), `activity.graph.step-write-overlaps-capture`, `activity.graph.script-computed-write` (Warning) | `GraphActivityProvider.ValidateAsync` and `CompileAsync` resolve the `IStepVariableWriteAnalyzer` (Workflows.Design.Validations) through the provider's scope factory with the body's own variables as its root variables; its step writers join the unordered-write warning. The feature always composes one (`DataSelectionAnalyzerCompositionCheck`); only a provider built directly without a scope factory or analyzer checks the body's captures only. See [variable write order](../../../../../docs/reference/variable-write-order.md). | Implemented |

The provider may reference provider-neutral Design and Runtime Core contracts to compile executable material. It must not reference the graph Runtime implementation, Runtime API, or a concrete persistence provider.

## Overridable contracts

None. This feature contributes implementations keyed by provider identity; it does not install replaceable
single-owner defaults.

## Implementable contributor interfaces

| Contract | Owning layer | Registration and consumer | Known implementation |
|---|---|---|---|
| `IActivityProvider` | Activity Design Core | Provider features register one implementation per stable provider key. `IActivityProviderRegistry` and Activity Design authoring services consume it; duplicate provider keys fail. | `GraphActivityProvider` |
| `IActivityProviderReferenceRewriter` | Activity Design Core | Provider features register schema-aware rewriters as enumerable contributors. Publishing persistence consumes them when applying upgrade plans to opaque provider manifests. | `GraphActivityProviderReferenceRewriter` |
| `IActivityTemplateProviderCompiler` | Workflows Publishing Core | Provider features register one compiler per stable provider/schema pair. `IActivityTemplateProviderCompilerRegistry` and `ActivityTemplateCompiler` consume it. | `GraphActivityProvider` |
| `IActivityTemplateDependencyDiscoverer` | Workflows Publishing Core | Provider features register one discoverer per stable provider/schema pair. `IActivityTemplateDependencyDiscovererRegistry` and `ActivityTemplateCompiler` consume it. | `GraphActivityProvider` |
| `IPortableExpressionSourceValidator` | Expressions Core | Optional language features register singleton contributors matched by syntax. Graph Design attaches their findings to the authored output mapping. | Portable expression language features |
| `IDraftValidator` | Workflows Design Validations Core | Features register enumerable scoped validators; the draft validation gate runs them all and promotion refuses a Draft with errors. | `CompleteOutsideGraphDraftValidator` *(cross-domain)* |
| `IActivityDataSelectionDocumentProjector` | Workflows Design Validations Core | `TryProjectAsync(manifest, contract, resourceId, contractRevision, cancellationToken)` returns the actual closed graph body/input/output/variable document or null for another provider/schema. Activity Design and Publishing coordinators require one matching owner after authorization. | `GraphActivityProvider` *(cross-domain)* |

This analysis projection is a cross-domain contribution to Workflows Design Validations, not a new
persisted workflow or a scoped service captured by the singleton provider. It reads no stores and fails
on malformed owned manifests. `ActivityTemplateCompiler` and Activity Design API consume it through the
same shared analyzer; that contract's replacement/collection rules live in the
[Validations catalog](../../../../Workflows/src/Design/Validations/Elsa.Workflows.Design.Validations/EXTENSION_POINTS.md).

At draft time the provider recognises `Complete` nodes through `IActivityDefinitionLookup`, resolved in a scope
created from `IServiceScopeFactory` because the provider is a singleton; without a registered lookup, draft
validation cannot credit `Complete` nodes and compilation remains the exact check.

The owning replacement and composition rules remain in the
[Activity Design API catalog](../../Design/Api/EXTENSION_POINTS.md) and
[Workflows Publishing catalog](../../../../Workflows/src/Publishing/Api/EXTENSION_POINTS.md).
`ActivityDiagnosticOrderer.Order(IEnumerable<ActivityDiagnostic>)` applies the stable public diagnostic
ordering before results leave the provider boundary.

## Events

None.

## Registered handlers and startup work

- Mediator or notification handlers: none.
- Startup initializers, background tasks, or hosted services: none.

`ActivityTemplateCompilation.ExecutableRoot` is a typed `ExecutableNode`. The graph provider pins its
stable descriptor, value-flow contract, dynamic input/result projection schema, and exact runtime
requirements before Publishing hashes and places the immutable template.
