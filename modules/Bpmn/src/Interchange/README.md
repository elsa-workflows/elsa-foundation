# Elsa.Activities.Bpmn.Interchange

The registered BPMN interchange module converts XML/BPMNDI through released `Bpmn.Interchange` **0.5.0**, then binds representable work to Foundation's existing `elsa.bpmn.structure` **1.0.0** authored envelope. Foundation retains `childNodeId`, `listenerNodeId`, exact catalog references, variables, default-flow markers and designer data. The [Composite package](../Composite/README.md) supplies the host adapter. XML fidelity and host execution readiness are distinct results.

`IBpmnDocumentImporter` analyzes/imports and `IBpmnDocumentExporter` exports. `ActivitiesBpmnInterchangeFeature` registers both interfaces and `IBpmnHostWorkBinder`. It specializes the [Design feature](../Design/README.md), so standalone interchange also installs authored structure/lowering and model pin contributions without a concrete runtime dependency. The normal Workbench enables this module. APIs and Studio use the registered services; direct port-only conversions do not establish published or browser compatibility.

## Host bindings and readiness

| Neutral work | Foundation binding |
|---|---|
| Supported duration wait | Delay with an invariant TimeSpan literal; the original ISO duration descriptor remains available for export. |
| Named message/signal wait | Event with `CanStartWorkflow=false`; normal runtime correlation/local/test-scope policy still applies. |
| Named publication | PublishEvent, using the durable first-delivery recipient snapshot when broadcast is requested. |
| Call Activity | Waited DispatchWorkflow with original definition/source binding; newly compiled capable parents opt into ordered child control. |
| Embedded subprocess/event-subprocess body | Nested BpmnProcess with external starts disabled and exact declared body/listener references. |

Catalog-backed imports resolve actual visible active recommended profile-1.0.0 activity publications, including build metadata. Missing or ambiguous inventory is an explicit readiness failure. Ordinary publication validation remains authoritative. An importer retains representable library descriptors/data even when the current host cannot execute their bindings. Date/cycle waits are reported Unsupported; Unknown never qualifies readiness. Retained condition expressions are not silently evaluated by a host that does not support them.

The library supplies its selected XML/semantic profile: coded errors, named events, links, compensation associations, transactions, event subprocesses, loops and default flows are interpreted under its released contracts. The [parity cut ledger](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/evidence/bpmn-adoption-0.5.0/cut-ledger.md) distinguishes supported neutral constructs, host policy and retained cuts. A retained XML element, valid graph or available library test does not imply that a Foundation work binding exists.

Default markers are derived from the source element's DefaultFlowId. Import/edit/export preserves Foundation's authored markers; it does not replace them with a library bindingRef envelope. Error classification is separate from ordinary host faults/incidents. Compensation handlers retain their associated ordinary bound task identities; called escalation is carried through real child-control sources rather than an authored marker alone.

## Exact task bindings

A task's own bound work travels as `elsa:taskBinding`: its exact activity version and literal inputs. `ExportAsync` writes it only when the visible catalog resolves the version and declares every bound input a portable literal; a sensitive, credential, connection or password input, an expression, an unresolvable version or input, an output capture, or a storage, evaluation or conversion setting leaves the whole binding out, reported for its element. Synchronous `Export` has no catalog and carries none.

Import never executes what a document says on its own. A retained binding is proposed on the task's capability with its version and input keys, and the task stays `RequiresBinding`, so `CanExecute` is false. Confirming the element (`confirmedBindings` on analyze or import) binds it; the catalog pass then refuses it as Unsupported unless it names an exact version (never a binding-profile placeholder) that this host's visible catalog can read and that declares every carried input as portable. Confirming an element with no retained binding is reported Degraded.

## Direct binding metadata retention

The optional authored element property `elsa.direct.binding` round-trips as `elsa:directBinding` in the existing Elsa vendor namespace. Interchange retains the exact JSON object, including future schema versions, with a limit of16KiB UTF-8 and a maximum depth of32. Malformed values and conflicting attributes under both vendor namespace aliases are refused with element context. Other unrepresented extension content still reports degradation; documents without the property emit no new binding attribute.

Metadata retention alone does not validate an executable profile or publish a process. Native `childNodeId` and listener bindings keep their existing meaning.

## Verification

The [post-deletion host and Studio qualification](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/specs/1006-bpmn-library-adoption/evidence/post-deletion-host-qualification.md) records normal UI import, default-flow editing, publication, a real published run, reload and downloaded XML. Actual ordinary compensation, called error/escalation, concurrent calls, legacy recovery and broadcast witnesses are linked from the [task ledger](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1006-bpmn-library-adoption/tasks.md). Each receipt names its source and scope. Final resulting-build/main qualification remains a separate delivery gate.

Permanent frozen authoring descriptors and the original runtime/interchange discovery baseline remain in [the extraction baseline](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/evidence/bpmn-extraction-baseline/README.md). Runtime graph checks use the released graph through the Foundation adapter; the retired embedded engine is not a validator fallback.

## Cross-domain contributions

`ActivitiesBpmnInterchange` registers a keyed `IEndpointFaultRenderer` contribution (`BpmnInterchangeFaultRenderer`) for its endpoint group; see the [API catalog](../../../../foundation/Api/src/EXTENSION_POINTS.md).
