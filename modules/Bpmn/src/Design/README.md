# BPMN authoring

This package owns the authored structure, child/outcome projection and executable lowering described by the approved
[package boundary](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/1179-agents/plan.md#d7--bpmn-runtimeauthoring-separation).
It depends on [neutral Core](../Core/README.md), Workflows Design Core and Validations Core. A BPMN process can be
authored but not published: the workflow engine does not run BPMN yet (#2907). [Extension points](EXTENSION_POINTS.md) record
the owning contracts and registration lifetimes.

Enable `ActivitiesBpmnDesign` in an authoring/publishing host. `ActivitiesBpmnInterchange` specializes
this feature and includes these registrations when configured directly. Repeated composition retains
one handler per structure kind/schema and two draft validators. `ActivitiesBpmn` registers the process activity itself.

## Cross-domain contributions

- Workflows Design [`IActivityStructureHandler`](../../../Workflows/src/Design/Api/EXTENSION_POINTS.md#iactivitystructurehandler-core--elsaworkflowsdesigncore):
  the singleton `BpmnStructureHandler` retains schema 1 projection/lowering. The singleton
  `BpmnDocumentStructureHandler` and `BpmnDocumentScopeViewHandler` provide the retention/query contract below.
- Workflows Design Validations `IDraftValidator`: scoped `BpmnScopeViewSourceValidator` rejects physical
  derived views; `BpmnDocumentAdmissionValidator` reports the interim execution-closed diagnostic.

## Complete-document retention

Internal authored schema `elsa.bpmn.structure@2.0.0` retains the original `documentXml` string,
selected `processId`, disjoint native `activities`, identity-linked `bindings`, scoped `variables`
and optional compact `scopeHeaders`. XML alone owns standard BPMN semantics, extensions and DI.
Competing flat graph/diagram fields, ambiguous identities, duplicate records and incomplete native
ownership refuse before projection or replacement. Unsupported standard XML and opaque native/binding
metadata remain retained. Reading a document never serializes its XML back into another string.

Configured standard scopes retain only their native invocation headers: XML scope ID, native node ID,
exact activity version, arguments, variables and placement. Nested traversal derives pure
`elsa.bpmn.scope-view@1.0.0` nodes from the physical owner and scope address. Child replacement folds
only owned native configuration and headers into that owner, refuses foreign snapshot changes and
composes sibling edits. Native Sequence bodies keep their own child slots. Independent standard
processes remain outside the selected process's lexical tree and have separate query views.

The separate [ownership projection](../../../Workflows/src/Design/Api/EXTENSION_POINTS.md#iactivitystructurehandler-core--elsaworkflowsdesigncore)
exposes all physical native roots and compact-header node IDs for presentation retention, including
independent processes. EF metadata pruning uses that projection without exposing those processes to
selected-process lexical queries. Removed physical ownership still prunes its presentation records.
Source/admission validation also traverses real physical roots through the registered structure service,
falling back to the default handler service; compact-header IDs remain presentation identities only.

Malformed JSON and XML at these parser boundaries throw the existing BPMN Core
`BpmnDocumentSourceException` with the original `JsonException` / `XmlException` as `InnerException`
and the owning node/process or view/scope identifiers. This changes neither schema-1 handling nor
explicit structural rejections; unsupported but well-formed XML remains retained.

The structure listing exposes the exact schema 2 retention payload; transient scope views expose no
authoring payload schema. These handlers provide no execution or result-order capability. Their
child-result facts remain Unknown, including linear-looking XML; schema 1's separately proven
`BpmnLinearChildResultAnalysis` remains unchanged. Projected Decision outcome names describe authored
routing only and do not certify result availability or execution support.

The ordinary inline draft-validation gate checks physical activity positions and follows actual native
slots rather than scanning arbitrary JSON strings. A valid derived view cannot be submitted as a root
or child source. Complete documents remain saveable through ordinary create/update commands while
`Bpmn/ExecutionCapability` reports that execution is not qualified. Schema 2 and scope-view compilation
throw on every route in this slice; no contextual lowerer, Graph compiler or publishing override is added.
Raw persistence paths that bypass the owning validation gate are not authorized by this contribution.

This is the backend retention slice of [spec 1224](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/1224-optional-bpmn-js-editor/delivery-slices.md).
Complete-source interchange/capability negotiation, semantic execution admission, lowering and actual
editor activation belong to later slices. Public XML is not the internal editor switch transport.
Whole-document clone/upgrade and identity transforms must inventory every configured process or refuse
before mutation: selected-process traversal is incomplete, and a stateless handler cannot infer a previous
root identity. Ownership addition/removal requires an explicit atomic document edit.
