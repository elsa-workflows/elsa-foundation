import type { ActivityPaletteHints } from "./graph-authoring/activityPaletteContext";
import type {
  StudioActivityDescriptor,
  StudioActivityInputOption,
  StudioExpressionDescriptor,
  StudioTestRunDriverAction,
  StudioTestRunOptionDescriptor,
  StudioTestRunModeDescriptor,
  StudioTestRunWaitDescriptor,
  StudioWorkflowRunInputDescriptor,
  StudioWorkflowRunInputTypeMetadata
} from "@elsa-workflows/studio-sdk";

export type WorkflowDefinitionPublicationState = "draft" | "published" | "retracted" | "retired";

export interface WorkflowDefinitionsResponse {
  definitions: WorkflowDefinitionSummary[];
  page?: number;
  pageSize?: number;
  totalCount?: number;
  nextContinuationToken?: string | null;
  isPaged?: boolean;
}

export interface WorkflowExecutablesResponse {
  executables: WorkflowExecutableSummary[];
}

export interface WorkflowDefinitionSummary {
  id: string;
  name: string;
  description?: string | null;
  createdAt: string;
  lastModifiedAt: string;
  deletedAt?: string | null;
  draftId?: string | null;
  latestVersionId?: string | null;
  latestVersion?: string | null;
  /** Exact source of the mutable draft; a draft has no assigned version of its own. */
  draftSourceVersionId?: string | null;
  draftSourceVersion?: string | null;
  /** Version currently published by the host, independent of the latest saved version. */
  publishedVersionId?: string | null;
  publishedVersion?: string | null;
  versionCount: number;
  /** Server publication lifecycle. Omitted on design-only hosts. */
  publicationState?: WorkflowDefinitionPublicationState | null;
  /** Organizational placement, intentionally separate from the authored workflow state. */
  folderId?: string | null;
  /** Root-to-containing-folder projection for result navigation; IDs are opaque. */
  folderBreadcrumb?: WorkflowFolderBreadcrumbItem[];
  tags?: { tagId: string; valueId?: string | null }[];
  favorite?: boolean;
  permissions?: { canAssignTags?: boolean; canManageFolders?: boolean; canManageTags?: boolean; canShareViews?: boolean };
}

export interface WorkflowFolderBreadcrumbItem {
  id: string;
  name: string;
}

export interface WorkflowFolder {
  id: string;
  parentId?: string | null;
  name: string;
  normalizedName: string;
  createdAt: string;
  lastModifiedAt: string;
  revision?: string;
}

export interface WorkflowFolderDetail {
  folder: WorkflowFolder;
  ancestors: WorkflowFolder[];
}

export type DefinitionListState = "active" | "deleted" | "all";

export interface WorkflowDefinitionDetails {
  definition: WorkflowDefinitionSummary;
  draft?: WorkflowDraft | null;
  versions: WorkflowVersionSummary[];
}

export interface WorkflowVersionSummary {
  id: string;
  version: string;
  createdAt: string;
}

export interface WorkflowDefinitionVersionDetails {
  id: string;
  version: string;
  definition: Pick<WorkflowDefinitionSummary, "id" | "name" | "description" | "createdAt" | "lastModifiedAt">;
  state: WorkflowDefinitionState;
  layout: DesignMetadataRecord[];
  activityPresentation?: ActivityPresentationRecord[];
}

export interface WorkflowDraft {
  id: string;
  definitionId: string;
  sourceVersionId?: string | null;
  state: WorkflowDefinitionState;
  layout: DesignMetadataRecord[];
  activityPresentation?: ActivityPresentationRecord[];
  validationErrors: ValidationError[];
  /**
   * The server's identity of this saved draft, returned by the draft endpoints. Only the copy the server acknowledged
   * is a valid request base; a live draft edited since keeps an older value.
   */
  authoringRevision?: string;
}

export interface IncidentStrategyReference {
  alias: string;
  version: string;
}

export interface IncidentStrategyDescriptor extends IncidentStrategyReference {
  displayName: string;
  description?: string | null;
}

export interface IncidentStrategiesResponse {
  items: IncidentStrategyDescriptor[];
  defaultStrategy: IncidentStrategyReference;
}

/** When a run's state is committed, and therefore what a crash costs. Unset means the host's default applies. */
export type PersistenceMode = "Durable" | "Balanced" | "Ephemeral";

/** Whether a run's inspection evidence is exact per activity or folded to a commit boundary. */
export type InspectionGranularity = "activity-level" | "boundary-level";

export interface WorkflowStrategyOptions {
  incidentStrategy?: IncidentStrategyReference | null;
  persistenceMode?: PersistenceMode | null;
  [key: string]: unknown;
}

export interface WorkflowDefinitionState {
  variables?: VariableDefinition[];
  rootActivity?: ActivityNode | null;
  inputs?: unknown[];
  outputs?: unknown[];
  workflowActivityOptions?: unknown;
  strategyOptions?: unknown;
}

export interface ActivityNode {
  nodeId: string;
  activityVersionId: string;
  inputs: unknown[];
  outputs: unknown[];
  structure?: ActivityNodeStructure | null;
  // Present on engine-intrinsic nodes (Set Variable / Set Output, foundation #929/#942): declares an
  // engine-owned operation authored as a graph node that neither references an activity catalog version
  // nor activates a CLR activity at runtime. Mirrors Elsa.Workflows.Design.Core.Models.AuthoredWorkflowIntrinsic.
  intrinsic?: AuthoredWorkflowIntrinsic | null;
  [key: string]: unknown;
}

// The authored-intrinsic block carried on an intrinsic ActivityNode (foundation AuthoredWorkflowIntrinsic).
// `kind` is the engine-intrinsic kind ("Set" for Set Variable, "SetOutput" for Set Output — the enum member
// name; the backend enum converter reads it case-insensitively). `valueType` pins the portable value type
// (there is no CLR input contract to infer it from), and `variable` is the write target for variable-writing
// kinds (Set); it is absent for Set Output, which names its output via the literal `name` input instead.
export interface AuthoredWorkflowIntrinsic {
  kind: string;
  valueType?: ArgumentType | null;
  variable?: VariableReference | null;
}

export interface ActivityNodeStructure {
  kind: string;
  schemaVersion: string;
  payload: Record<string, unknown>;
}

export interface DesignMetadataRecord {
  nodeId: string;
  x: number;
  y: number;
  width?: number | null;
  height?: number | null;
  additionalProperties?: Record<string, unknown> | null;
}

export interface ActivityPresentationRecord {
  nodeId: string;
  displayName?: string | null;
  description?: string | null;
}

export interface ValidationError {
  path?: string | null;
  // Backend `ValidationError.Type` (e.g. "Expressions/UnresolvedVariable"); serialized as `type`.
  // `code` is kept for backward-compatible readers but the backend never populates it.
  type?: string | null;
  code?: string | null;
  message?: string | null;
  /**
   * Backend `ValidationError.Severity`: `Error` blocks publication, `Warning` is reported and does not block. A missing
   * value reads as `Error` (spec 261 FR-515).
   */
  severity?: "Error" | "Warning" | string | null;
  [key: string]: unknown;
}

export interface ActivityCatalogResponse {
  activities: ActivityCatalogItem[];
}

export interface ActivityCatalogItem {
  activityVersionId: string;
  activityTypeKey: string;
  /** The runtime type a compiled node carries when the CLR activity declares one (e.g. `Elsa.HttpEndpoint`); absent otherwise. */
  runtimeActivityType?: string | null;
  /** The type publication pins for a CLR activity's whole result (`$result`), e.g. `Object` for `Activity<object?>`; absent when it has none. */
  result?: { alias: string; collectionKind: string } | null;
  version: string;
  category: string;
  displayName: string;
  description?: string | null;
  executionType: string;
  icon?: string | null;
  iconName?: string | null;
  iconColor?: string | null;
  inputs: unknown[];
  outputs: unknown[];
  designFacets?: unknown[];
  /** The activity type is marked `[AccessesUndeclaredVariables]` (spec 1231 FR-026); absent on older backends. */
  accessesUndeclaredVariables?: boolean | null;
  paletteHints?: ActivityPaletteHints | null;
  available?: boolean;
  availabilityReason?: string | null;
  ports?: unknown[];
  containerStructure?: Record<string, unknown> | null;
  authoringTemplate?: ActivityNode;
  // Present only on built-in engine-intrinsic catalog entries (Set Variable, Set Output; foundation #942,
  // additive). Signals the client to materialize an intrinsic ActivityNode rather than a catalog activity
  // reference; older backends omit it and nothing new is shown. Absent ⇒ an ordinary catalog activity.
  intrinsic?: ActivityAuthoringIntrinsic | null;
  /** Where the catalog row came from (the API's provenance view): `CLR` or `Json` for a source-owned activity, `ActivityDefinitionDraft` for a design-authored one. */
  provenance?: { sourceKind?: string | null; sourceId?: string | null; featureId?: string | null } | null;
  /** Transient reusable identity derived from catalog and recommendation data; never part of ActivityNode wire state. */
  activityDefinitionId?: string;
  activityDefinitionVersionId?: string;
  activityDefinitionVersion?: string;
}

// The additive intrinsic block on a built-in engine-intrinsic catalog descriptor (foundation
// ActivityAuthoringIntrinsicView). `kind` is the authored intrinsic kind ("Set"/"SetOutput"); the
// input-key fields name which descriptor inputs the client maps onto the intrinsic's value, variable
// target, and (for Set Output) literal output name.
export interface ActivityAuthoringIntrinsic {
  kind: string;
  valueInputKey: string;
  variableInputKey?: string | null;
  outputNameInputKey?: string | null;
}

export type ActivityDescriptor = StudioActivityDescriptor;
export type ExpressionDescriptor = StudioExpressionDescriptor;

export interface ActivityInputOptionsResponse {
  options: StudioActivityInputOption[];
}

// Activity availability policy stack (mirrors Elsa.Activities.Design.Core.Models).
// Enum-valued fields arrive as either the numeric or string form depending on backend JSON config,
// so unions keep `number` alongside the named values; normalize with the helpers in activityAvailability.ts.
export type ActivityAvailabilityMode = "AllExcept" | "Only";

export interface ActivityAvailabilityRuleSet {
  activityTypes: string[];
  sets: string[];
}

export interface ActivityAvailabilitySettings {
  scope: string;
  mode: ActivityAvailabilityMode | number;
  rules: ActivityAvailabilityRuleSet;
}

export type ActivityAvailabilityDiagnosticState =
  | "Available"
  | "BlockedByHostBaseline"
  | "HiddenByManagementSettings"
  | "RemovedFromCatalog"
  | "UnresolvedReference";

export type ActivityAvailabilityPolicyLayer = "Catalog" | "HostBaseline" | "ManagementSettings";

export type ActivityAvailabilityReferenceKind = "ActivityType" | "ActivitySet";

export interface ActivityAvailabilityDiagnosticEntry {
  activityDefinitionId?: string | null;
  activityTypeKey?: string | null;
  displayName?: string | null;
  description?: string | null;
  category?: string | null;
  state: ActivityAvailabilityDiagnosticState | number;
  layer: ActivityAvailabilityPolicyLayer | number;
  referenceKind: ActivityAvailabilityReferenceKind | number;
  referenceName?: string | null;
  reason: string;
}

export interface ActivityAvailabilitySetDiagnostic {
  name: string;
  activityTypeKeys: string[];
}

export interface ActivityAvailabilityDiagnostics {
  items: ActivityAvailabilityDiagnosticEntry[];
  sets: ActivityAvailabilitySetDiagnostic[];
}

export interface SaveActivityAvailabilitySettingsRequest {
  scope?: string;
  mode: number;
  rules: ActivityAvailabilityRuleSet;
}

export type RuntimeDiagnosticsEvidenceLevel = "Off" | "Metadata" | "DiagnosticSnapshot" | "Payload";

export type RuntimeDiagnosticsSubject =
  | "workflowInputs"
  | "workflowOutputs"
  | "activityInputs"
  | "activityOutputs"
  | "incidents"
  | "diagnostics"
  | "containerVariables"
  | "durableValues"
  | "variableWrites";

export type RuntimeDiagnosticsSubjectOverrides = Partial<Record<RuntimeDiagnosticsSubject, RuntimeDiagnosticsEvidenceLevel>>;

export interface RuntimeDiagnosticsSettings {
  scope?: string | null;
  defaultLevel: RuntimeDiagnosticsEvidenceLevel;
  subjectOverrides?: RuntimeDiagnosticsSubjectOverrides | null;
  updatedAt?: string | null;
  updatedBy?: string | null;
}

export interface EffectiveRuntimeDiagnosticsSettings {
  defaultLevel: RuntimeDiagnosticsEvidenceLevel;
  subjectOverrides?: RuntimeDiagnosticsSubjectOverrides | null;
  limitationReasons?: string[] | null;
}

export interface RuntimeDiagnosticsSnapshotLimits {
  maxDepth: number;
  maxObjectProperties: number;
  maxArrayItems: number;
  maxStringLength: number;
  maxTotalBytes: number;
}

export interface RuntimeDiagnosticsHostPolicy {
  maximumLevel: RuntimeDiagnosticsEvidenceLevel;
  subjectMaximums?: RuntimeDiagnosticsSubjectOverrides | null;
  limitationReasons?: string[] | null;
  snapshotLimits?: RuntimeDiagnosticsSnapshotLimits | null;
}

export interface RuntimeDiagnosticsPermissions {
  canManage: boolean;
  canEnableFullPayloads: boolean;
}

export interface RuntimeDiagnosticsSettingsView {
  requested: RuntimeDiagnosticsSettings;
  effective: EffectiveRuntimeDiagnosticsSettings;
  hostPolicy: RuntimeDiagnosticsHostPolicy;
  permissions: RuntimeDiagnosticsPermissions;
}

export interface SaveRuntimeDiagnosticsSettingsRequest {
  scope?: string | null;
  defaultLevel: RuntimeDiagnosticsEvidenceLevel;
  subjectOverrides?: RuntimeDiagnosticsSubjectOverrides | null;
}

export interface ActivityDescriptorsResponse {
  items?: ActivityDescriptor[];
  activities?: ActivityDescriptor[];
  descriptors?: ActivityDescriptor[];
}

export interface ExpressionDescriptorsResponse {
  items?: ExpressionDescriptor[];
  descriptors?: ExpressionDescriptor[];
  expressionDescriptors?: ExpressionDescriptor[];
}

// A .NET type identity as the backend serializes it (Elsa.Primitives.Models.TypeInformation).
// The backend resolves a variable's CLR type from `namespace.typeName` via its well-known type
// registry, so those two fields carry the meaning; assembly fields round-trip but are not required
// for resolution of framework types.
export interface TypeInformation {
  typeName: string;
  namespace: string;
  assemblyName: string;
  assemblyVersion: string;
  [key: string]: unknown;
}

// A literal/expression argument value (Elsa.Activities.Design.Core.Models.ArgumentValue).
export interface ArgumentValue {
  value: unknown;
  expressionType: string;
  [key: string]: unknown;
}

// Collection-ness of an authored argument type (typed-argument-model wire contract).
// `Single` is a scalar; the rest wrap the element type. Absent on the wire ⇒ treated as `Single`.
export type CollectionKind = "Single" | "Array" | "List" | "HashSet";

export const collectionKinds: CollectionKind[] = ["Single", "Array", "List", "HashSet"];

// The type of an authored Variable/Input/Output. `alias` is a stable element-type identifier
// (bare for framework primitives like "String"/"Int32"; dotted for module types like
// "Elsa.Http.HttpRequest") — never a namespace/assembly/version. Unknown aliases round-trip unchanged.
export interface ArgumentType extends StudioWorkflowRunInputTypeMetadata {
  alias: string;
  collectionKind: CollectionKind;
  supportsNull?: boolean;
}

// Canonical scoped-variable declaration (Elsa.Expressions.Core.Models.VariableDefinition, ADR-0027).
// `referenceKey` is the stable identity; `name` is display-only. Workflow-scoped declarations live on
// `WorkflowDefinitionState.variables`; container-scoped declarations live on a container node's
// `structure.payload.variables` in this exact shape, so both round-trip through the state wire layer
// unchanged. The index signature preserves unknown fields authored elsewhere through edits.
export interface VariableDefinition {
  referenceKey: string;
  name: string;
  type: ArgumentType;
  storageDriverType?: string | null;
  default?: ArgumentValue | null;
  [key: string]: unknown;
}

// A structured reference to a scoped variable from an activity input (ADR-0027). `declaringScopeId`
// is the declaring container node id, or the workflow-scope sentinel for workflow-scoped variables.
export interface VariableReference {
  referenceKey: string;
  declaringScopeId?: string | null;
}

// A variable visible from a selected activity, nearest-scope first (backend VisibleVariableView).
export interface VisibleVariableView {
  referenceKey: string;
  name: string;
  scopeId: string;
  isWorkflowScope: boolean;
  type?: ArgumentType;
  /** Display label of the declaring scope when it is not the workflow or a container (a graph's own variables, spec 1244). */
  scopeLabel?: string;
}

// A non-blocking advisory that a container scope declares a name that shadows a visible ancestor
// declaration (backend ScopedVariableShadowingWarning). Shadowing is allowed; never an error.
export interface ScopedVariableShadowingWarning {
  scopeId: string;
  shadowedScopeId: string;
  name: string;
  referenceKey: string;
}

// Response of the scoped-variable design endpoint (elsa-foundation#285), wrapping
// ScopedVariableAuthoringContract.GetVisibleVariables + GetShadowingWarnings.
export interface ScopedVariableAnalysisResponse {
  visibleVariables: VisibleVariableView[];
  shadowingWarnings: ScopedVariableShadowingWarning[];
  /** For a selected script activity with a literal body: the variables the body may write (spec 1231 FR-036). */
  scriptWrites?: ScriptBodyWriteSet | null;
}

// The variables one script body may write, resolved as publication pins them (backend ScriptBodyWriteSet).
export interface ScriptWorkflowStateEffects {
  accessesState: boolean;
  outputNames: string[];
  writesCorrelationId: boolean;
  writesInstanceName: boolean;
  conservative: boolean;
  // Present only when true: every possible access is indirect (spec 1234 FR-011 as amended).
  indirectOnly?: boolean;
}

export interface ScriptBodyWriteSet {
  workflowState?: ScriptWorkflowStateEffects;
  variables: ScriptBodyWriteTarget[];
  mayWriteEveryVisibleVariable: boolean;
}

export interface ScriptBodyWriteTarget {
  name: string;
  scopeId: string;
  referenceKey: string;
}

export interface WorkflowManagementCapabilities {
  scopedVariableAnalysis?: boolean;
}

// Workflow inputs carry the argument-definition field set plus binding metadata. Collection-ness lives
// on `type.collectionKind` (the legacy `isArray` boolean is gone). `referenceKey` is the stable identity
// (a required positional on the backend InputDefinition). Defaults are typed JSON literals and use the
// backend's `defaultSyntax: "Literal"` contract; requiredness is checked before defaults.
export interface WorkflowInput extends StudioWorkflowRunInputDescriptor {
  referenceKey: string;
  name: string;
  type: ArgumentType;
  displayName: string;
  description: string;
  category: string;
  uiHint: string;
  storageDriverType: string | null;
  defaultValue?: unknown;
  defaultSyntax?: string | null;
  isRequired?: boolean;
  [key: string]: unknown;
}

// A workflow Input expression stores the declaration's stable identity, never its mutable display
// name or an unvalidated text expression.
export interface InputReference {
  referenceKey: string;
}

// Outputs are produced by activities, so they have a smaller field set than inputs (no default/storage).
// `referenceKey` is the stable identity (a required positional on the backend OutputDefinition).
export interface WorkflowOutput {
  referenceKey: string;
  name: string;
  type: ArgumentType;
  displayName: string;
  description: string;
  category: string;
  storageDriverType: string | null;
  [key: string]: unknown;
}

// A selectable argument element type from the Expressions domain's variable-types capability.
// `alias` is the join key against a stored `type.alias`; `defaultEditor` is an open hint for the
// default-value editor (text/number/checkbox/date/none — tolerate unknown values). `typeName` is a
// legacy fallback for older backends that returned it instead of `alias`.
export interface VariableTypeDescriptor {
  supportsNull?: boolean;
  alias: string;
  displayName?: string | null;
  category?: string | null;
  defaultEditor?: string | null;
  typeName?: string | null;
  description?: string | null;
}

export interface VariableTypeDescriptorsResponse {
  items?: VariableTypeDescriptor[];
  descriptors?: VariableTypeDescriptor[];
}

export interface CreateDefinitionRequest {
  activityPresentation?: ActivityPresentationRecord[];
  name: string;
  description?: string | null;
  initialState?: WorkflowDefinitionState | null;
  layout?: DesignMetadataRecord[];
  folderId?: string | null;
}

export interface PromoteDraftResponse {
  id: string;
  version: string;
}

/**
 * A single server-derived draft validation error (foundation #937). The R2 path is decomposed into a
 * node pointer (`nodeId`, null for workflow-scope) plus a `member` suffix, and the R3 category surfaces
 * as `code`. Shape of an entry in `GET design/workflows/drafts/{draftId}/validations`.
 */
export interface DraftValidationError {
  code: string;
  message: string;
  nodeId?: string | null;
  member?: string | null;
  severity?: string | null;
}

export interface DraftValidationsResponse {
  draftId: string;
  errors: DraftValidationError[];
}

export interface PublishedWorkflowResponse {
  artifactId: string;
  definitionId: string;
  definitionVersionId: string;
  artifactVersion: string;
  artifactHash: string;
  rootActivityId: string;
  nodeCount: number;
}

export interface StartWorkflowDraftTestRunRequest {
  layout?: DesignMetadataRecord[];
  definitionId: string;
  snapshotId: string;
  state: WorkflowDefinitionState;
  activityPresentation?: ActivityPresentationRecord[];
  artifactVersion?: string | null;
  inputs?: WorkflowExecutionInputs;
  start?: WorkflowTestRunStart;
  acknowledgeUnavailableExpressionValidation?: boolean;
}

export interface GetWorkflowDraftTestRunOptionsRequest {
  definitionId: string;
  snapshotId: string;
  state: WorkflowDefinitionState;
}

export interface WorkflowDraftTestRunOptionsView {
  artifactHash?: string;
  inputContract?: WorkflowTestRunInputContract | null;
  options: WorkflowTestRunOption[];
  diagnostics?: TestRunOptionsDiagnostic[];
}

export interface WorkflowTestRunInputContract {
  version: number;
  inputs: Array<{
    name: string;
    type: ArgumentType;
    isRequired: boolean;
    isNullable?: boolean;
    supportsNull?: boolean;
    defaultValue?: unknown | null;
    hasDefaultValue?: boolean;
  }>;
}

export interface TestRunOptionsDiagnostic {
  code: string;
  message: string;
  nodeId?: string | null;
}

export type WorkflowTestRunWait = StudioTestRunWaitDescriptor;

export interface WorkflowTestRunWaitsView {
  waits: WorkflowTestRunWait[];
}

export interface WorkflowTestRunWaitEventRequest {
  waitId: string;
  deliveryId: string;
  modeId: string;
  data?: unknown;
}

export interface WorkflowTestRunWaitEventView {
  status: "Delivered" | "AlreadyDelivered" | "Pending" | "NoLongerWaiting" | "Rejected" | string;
  reason?: string | null;
}

export type WorkflowTestRunOption = StudioTestRunOptionDescriptor;
export type WorkflowTestRunMode = StudioTestRunModeDescriptor;

export type WorkflowTestRunStart =
  | { kind: "direct" }
  | { kind: "trigger"; optionId: string; modeId: string; data?: unknown };

export type WorkflowExecutionInputs = Record<string, unknown>;

export interface WorkflowTestRunView {
  testRunId: string;
  definitionId: string;
  definitionVersionId: string;
  artifactId?: string | null;
  workflowExecutionId?: string | null;
  status: string;
  commandDispatchStatus?: string | null;
  activityCount?: number | null;
  incidentCount?: number | null;
  reason?: string | null;
  expiresAt?: string | null;
  metadata?: Record<string, string>;
  driverAction?: StudioTestRunDriverAction | null;
}

// An artifact row in the executables list (backend WorkflowExecutableRowView, elsa-foundation#598 P1).
// Rows are content-addressed artifacts; the flat Definition*/Published*/Source* fields mirror the newest
// reference for backward compatibility, and `references` carries every Source Reference newest-first.
// `references` remains optional while Runtime's canonical summary and detailed provenance views converge.
export interface WorkflowExecutableSummary {
  artifactId: string;
  artifactVersion: string;
  artifactHash: string;
  definitionId: string;
  definitionVersionId: string;
  createdAt: string;
  publishedAt?: string | null;
  deletedAt?: string | null;
  sourceKind?: string | null;
  sourceId?: string | null;
  sourceVersion?: string | null;
  rootActivityType: string;
  rootActivityVersion: string;
  nodeCount: number;
  resumeTargetCount: number;
  references?: WorkflowExecutableReference[];
}

// The executables list scope filter (plan §3): the default view shows only artifacts with at least one
// live Published reference.
export type WorkflowExecutableListScope = "published" | "test-runs" | "all";

// One Source Reference (ADR 0038/0040): a self-contained per-publish record pointing at an artifact.
// `scope` is "Published" or "TestRun"; a reference with `deletedAt` is retired, one past `expiresAt`
// is expired — either way it no longer keeps the artifact runnable.
export interface WorkflowExecutableReference {
  sourceReferenceId: string;
  artifactId: string;
  /**
   * Canonical executable-source discriminator. Runtime API v1 may also emit the deprecated `sourceType`
   * compatibility alias, but Studio deliberately does not model or consume it; the alias is removed in v2.
   */
  sourceKind?: string | null;
  sourceId?: string | null;
  sourceVersion?: string | null;
  definitionId: string;
  definitionVersionId: string;
  artifactVersion: string;
  createdAt: string;
  publishedAt?: string | null;
  scope: string;
  expiresAt?: string | null;
  deletedAt?: string | null;
  deletedReason?: string | null;
  publicationId?: string | null;
  slotId?: string | null;
  authoredInputs?: WorkflowExecutableAuthoredInput[] | null;
  authoredInputsAccess?: string | null;
}

export interface WorkflowExecutableAuthoredInput {
  executableNodeId: string;
  inputKey: string;
  expressionType?: string | null;
  value?: unknown;
  isSensitive?: boolean;
  accessState?: string | null;
  access?: string | null;
}

export interface WorkflowExecutableCompiledInput {
  executableNodeId: string;
  binding: WorkflowExecutableInputBinding;
  accessState?: string | null;
  access?: string | null;
}

export interface WorkflowExecutableInputSources {
  artifactId: string;
  sourceReferenceId: string;
  accessState?: string | null;
  /** Compatibility alias emitted by early Foundation previews. */
  access?: string | null;
  authoredInputs: WorkflowExecutableAuthoredInput[];
  compiledInputs: WorkflowExecutableCompiledInput[];
}

// Compact flowchart wiring projected with an executable node. Endpoints refer to authored node ids;
// geometry remains owned by the chosen reference's Layout Sidecar.
export interface WorkflowExecutableConnectionEndpoint {
  nodeId: string;
  port?: string | null;
}

export interface WorkflowExecutableConnection {
  source: WorkflowExecutableConnectionEndpoint;
  target: WorkflowExecutableConnectionEndpoint;
}

// A node in the Execution Material tree served by GET /executables/{artifactId}. Input bindings are
// compact summaries (secrets stay references, never literals); only the structure kind and compact
// routing topology is projected, never the authored structure or descriptor payload.
export interface WorkflowExecutableNode {
  executableNodeId: string;
  authoredActivityId: string;
  activityType: string;
  activityTypeVersion: string;
  structureKind?: string | null;
  inputBindings: WorkflowExecutableInputBinding[];
  childSlots: WorkflowExecutableChildSlot[];
  connections?: WorkflowExecutableConnection[];
  outputCaptures?: WorkflowExecutableOutputCapture[] | null;
  /** Outcomes pinned in the executable, independent of the current authoring catalog. */
  outcomes?: string[] | null;
  bpmnStructure?: WorkflowExecutableBpmnStructure | null;
}

export interface WorkflowExecutableBpmnStructure {
  elements: {
    elementId: string;
    elementType: string;
    childNodeId?: string | null;
    name?: string | null;
  }[];
  sequenceFlows: {
    flowId: string;
    sourceRef: string;
    targetRef: string;
    name?: string | null;
    conditionOutcome?: string | null;
    isDefault?: boolean;
  }[];
}

// A compiled output capture on an executable node; `conversionPlan` is the pinned ValueConversionPlan
// (camelCase properties, PascalCase enum values) resolved from the authored conversion request.
export interface WorkflowExecutableOutputCapture extends Record<string, unknown> {
  outputName: string;
  valueId?: string | null;
  type?: Record<string, unknown> | null;
  lifecycle?: string | null;
  storage?: string | null;
  conversionPlan?: Record<string, unknown> | null;
}

export interface WorkflowExecutableChildSlot {
  name: string;
  activities: WorkflowExecutableNode[];
}

export interface WorkflowExecutableInputBinding {
  inputName: string;
  inputKey?: string | null;
  source: string;
  isSensitive?: boolean;
  literalValue?: unknown;
  expression?: WorkflowExecutableExpressionBinding | null;
  activityOutput?: Record<string, unknown> | null;
  durableValue?: Record<string, unknown> | null;
  reference?: Record<string, unknown> | null;
  metadata?: Record<string, unknown> | null;
  summary?: string | null;
  // The pinned ValueConversionPlan for this binding (mode/operation/profile/limits/fingerprint);
  // omitted for sensitive bindings and legacy executables published before conversion plans existed.
  conversionPlan?: Record<string, unknown> | null;
  [key: string]: unknown;
}

export interface WorkflowExecutableExpressionBinding extends Record<string, unknown> {
  language: string;
  expression: string;
  resultType?: unknown;
  metadata?: Record<string, unknown> | null;
}

// The reference the detail endpoint rendered the Layout Sidecar from, and how it was chosen:
// "requested" (?ref= resolved), "newest-live", or "newest" (no live reference remains).
export interface WorkflowExecutableChosenReference {
  sourceReferenceId: string;
  selection: string;
  layout: DesignMetadataRecord[];
  activityPresentation?: WorkflowExecutableActivityPresentation[] | null;
  authoredInputs?: WorkflowExecutableAuthoredInput[] | null;
  authoredInputsAccess?: string | null;
}

export interface WorkflowExecutableActivityPresentation {
  executableNodeId: string;
  displayName?: string | null;
  description?: string | null;
}

// The executable detail response (plan §3): identity block, Execution Material node tree, the chosen
// reference's layout, and the full reference list. Assembled without consulting the definition table,
// so it stays inspectable where its source definition does not exist.
export interface WorkflowExecutableDetails {
  producerIdentity?: { artifactId: string; artifactHash: string; definitionId: string; definitionVersionId: string; artifactVersion: string } | null;
  inputContract?: WorkflowTestRunInputContract | null;
  artifactId: string;
  artifactHash: string;
  createdAt: string;
  rootActivityType: string;
  rootActivityVersion: string;
  nodeCount: number;
  resumeTargetCount: number;
  rootActivity: WorkflowExecutableNode;
  chosenReference?: WorkflowExecutableChosenReference | null;
  references: WorkflowExecutableReference[];
}

export interface WorkflowExecutableRunResponse {
  workflowExecutionId?: string | null;
  runId?: string | null;
  executionId?: string | null;
  persistenceOutcome?: string | null;
  actorStatus?: string | null;
}

export interface WorkflowInstanceSummary {
  instanceName?: string | null;
  workflowExecutionId: string;
  artifactId: string;
  definitionId: string;
  definitionVersionId: string;
  artifactVersion: string;
  artifactHash: string;
  runKind?: string | null;
  status: string;
  subStatus?: string | null;
  createdAt: string;
  startedAt?: string | null;
  updatedAt?: string | null;
  completedAt?: string | null;
  correlationId?: string | null;
  parentWorkflowExecutionId?: string | null;
  tenantId?: string | null;
  sourceReferenceId?: string | null;
  publicationId?: string | null;
  slotId?: string | null;
  sourceKind?: string | null;
  sourceId?: string | null;
  sourceVersion?: string | null;
  /** Null when the host does not count a run's activities (a kernel host); never read that as 0. */
  activityCount?: number | null;
  /** Null when the host does not count a run's incidents (a kernel host); never read that as 0. */
  incidentCount?: number | null;
  /** Current unresolved incidents, excluding Resolved and Suppressed; absent on older Runtime hosts. */
  activeIncidentCount?: number | null;
  /** Current blocking incidents; absent on older Runtime hosts. */
  blockingIncidentCount?: number | null;
  /** Omitted by hosts without a per-run action permission hint. */
  canManage?: boolean | null;
}

export interface WorkflowOutputValue {
  value: unknown;
  isRedacted: boolean;
  redactionReason?: string | null;
  capturedAt: string;
  captureMode?: string | null;
}

export interface WorkflowInstanceDetails {
  instance: WorkflowInstanceSummary;
  /** Missing on older hosts; an empty collection means no captured outputs. */
  outputs?: Record<string, WorkflowOutputValue>;
  activities: ActivityExecutionStateSummary[];
  /** The run serves its timeline through the activity browse operation. */
  activitiesDeferred?: boolean;
  /** Present when Runtime bounded the activity summaries and another page is available. */
  activityNextContinuationToken?: string | null;
  incidents?: IncidentStateSummary[] | null;
  /** The caller's permissions for this run (spec 260 FR-416); an older host omits it, which reads as "may not manage". */
  permissions?: WorkflowInstancePermissions | null;
  /** Run checkpoint cadence (`Durable`, `Balanced`, `Ephemeral`); absent on older Runtime hosts. */
  persistenceMode?: PersistenceMode | null;
  /** `activity-level` when Durable, otherwise `boundary-level`; absent on older Runtime hosts. */
  inspectionGranularity?: InspectionGranularity | null;
  /** Spec 1229 FR-009: the run's lost-update warnings, summed over its activity executions; absent on older hosts. */
  lostUpdateWarningCount?: number | null;
  /** Spec 1266: each workflow variable's current value; absent when the host does not read them for this run. */
  variables?: WorkflowVariableValue[] | null;
}

/** A workflow variable's current value (spec 1266): `presence` is `present`, `null` or `absent`; a redacted one has neither. */
export interface WorkflowVariableValue {
  key: string;
  name: string;
  value?: unknown;
  presence?: "present" | "null" | "absent" | string | null;
  isRedacted: boolean;
  redactionReason?: string | null;
}

/** A display hint: the endpoints still enforce every permission. */
export interface WorkflowInstancePermissions {
  canManage: boolean;
  canInspectValues: boolean;
}

/**
 * A module's read-only projection of a live structural activity's private state (spec 260 R-6), such as a compensation
 * scope's journal. `view` is null when `available` is false; `unavailableReason` then says why.
 */
export interface ActivityStateView {
  workflowExecutionId: string;
  activityExecutionId: string;
  executableNodeId: string;
  activityStatus: string;
  available: boolean;
  unavailableReason?: "StateCleared" | "NoProjector" | string | null;
  viewKind?: string | null;
  viewVersion?: number | null;
  canInspectValues: boolean;
  view?: unknown;
}

export interface ActivityExecutionInspection {
  workflowStateEffects?: string[];
  workflowStateEffectReceipts?: { attemptId: string | null; acceptedAt: string; transition: "Completion" | "Suspension"; kinds: string[] }[];
  activityExecutionId: string;
  workflowExecutionId: string;
  executableNodeId: string;
  authoredActivityId: string;
  activityType: string;
  activityTypeVersion: string;
  status: string;
  subStatus?: string | null;
  executionSequence: number;
  scheduledAt: string;
  startedAt?: string | null;
  completedAt?: string | null;
  firstCheckpointId?: string | null;
  lastCheckpointId?: string | null;
  lastCommittedAt?: string | null;
  provenance: ActivitySchedulingProvenance;
  outcomeNames: string[];
  bookmarks: ActivityExecutionBookmarkSummary[];
  incidents: ActivityExecutionIncidentSummary[];
  valueSnapshots: ActivityExecutionInspectionValueSnapshot[];
  attempt?: ActivityExecutionAttempt | null;
  boundary?: ActivityExecutionBoundary | null;
  metadata: Record<string, string>;
  /** Spec 1221 write-history records of this execution; absent when it wrote no variable or on older hosts. */
  variableWrites?: VariableWriteRecordView[] | null;
  /** The completion a `Fault` lost update refused; its presence is when Accept recorded completion is offered. */
  recordedCompletion?: RecordedCompletionView | null;
  /** The input evaluations a background admission refresh superseded. */
  inputRefreshes?: ActivityInputRefreshView[] | null;
  /** Spec 1228: the warnings this execution raised, input expressions first; absent when none or on older hosts. */
  warnings?: ExecutionWarningView[] | null;
}

/**
 * One warning an execution raised (spec 1228, the shared run-time warning channel). It changed and refused nothing, and
 * it never carries a value: `details` names paths, inputs and variables only.
 */
export interface ExecutionWarningView {
  code: string;
  severity: "Warning" | "Information" | string;
  message: string;
  /** `input` for an input expression's warning, `step` for the activity's own. */
  source: "input" | "step" | string;
  inputKey?: string | null;
  executableNodeId: string;
  activityExecutionId: string;
  details: Record<string, string>;
}

/**
 * Where a variable-lifecycle value stands (spec 1229 FR-006). The view never carries the value: a captured `null` is
 * `captured`. `evidenceId` names the activity value evidence the payload read resolves; an operational value (overwritten
 * or refused) becomes readable through the write-history read of spec 1229.
 */
export interface VariableLifecycleValueState {
  state: "captured" | "omitted" | "redacted" | "expired" | string;
  digest?: string | null;
  evidenceId?: string | null;
  isOperational?: boolean;
}

export interface VariableWriterView {
  source: string;
  executableNodeId?: string | null;
  invocationId?: string | null;
  attemptId?: string | null;
}

export type VariableWriteOutcome = "Blind" | "Current" | "LostUpdateWarning" | "ReturnedValue" | "LostUpdateFault" | "AcceptedOverride";

export interface VariableWriteRecordView {
  scopeId: string;
  frameId?: string | null;
  variableKey: string;
  writer: VariableWriterView;
  outcome: VariableWriteOutcome | string;
  baseVersion?: number | null;
  currentVersion: number;
  newVersion: number;
  commitOrder: number;
  commitSequence?: number | null;
  occurredAt: string;
  overwrittenWriter?: VariableWriterView | null;
  writtenValue?: VariableLifecycleValueState | null;
  overwrittenValue?: VariableLifecycleValueState | null;
  rejectedValue?: VariableLifecycleValueState | null;
}

export interface RecordedCompletionView {
  selectionState: string;
  outcomeNames: string[];
  attemptId: string;
  attemptOrdinal?: number | null;
  variableWrites: Array<{ variableKey: string; value: VariableLifecycleValueState }>;
}

export interface ActivityInputRefreshView {
  supersededEvaluation: number;
  replacedByEvaluation: number;
  supersededMaterializedAt: string;
  refreshedAt: string;
  changes: Array<{ scopeId: string; variableKey: string; readVersion: number; currentVersion: number }>;
  supersededInputs: Array<{ inputKey: string; value: VariableLifecycleValueState }>;
}

export interface ActivityExecutionAttempt {
  attemptNumber: number;
  firstAttemptActivityExecutionId: string;
  previousAttemptActivityExecutionId?: string | null;
  nextAttemptActivityExecutionId?: string | null;
  totalAttempts?: number | null;
}

export interface ActivityInvocationOriginSegment {
  kind: string;
  id: string;
}

export interface ActivityExecutionHierarchyAggregate {
  status: string;
  total: number;
  scheduled: number;
  running: number;
  suspended: number;
  completed: number;
  faulted: number;
  cancelled: number;
  blockingIncidentCount: number;
  retryCount: number;
  lastExecutionSequence: number;
}

export interface ActivityExecutionBoundary {
  kind: string;
  definitionId: string;
  definitionVersionId: string;
  version: string;
  templateHash: string;
  invocationOrigin: ActivityInvocationOriginSegment[];
  executionScopeId: string;
  hasChildren: boolean;
  directChildCount: number;
  committedDescendantCount: number;
  aggregate: ActivityExecutionHierarchyAggregate;
  layoutAvailable: boolean;
}

export interface ActivityExecutionHierarchyRoot {
  workflowExecutionId: string;
  activityExecutionId: string;
  executionScopeId: string;
  definitionVersionId: string;
  templateHash: string;
}

export interface ActivityExecutionHierarchyItem {
  activityExecutionId: string;
  workflowExecutionId: string;
  executableNodeId: string;
  authoredActivityId: string;
  activityType: string;
  activityTypeVersion: string;
  status: string;
  subStatus?: string | null;
  executionSequence: number;
  scheduledAt: string;
  startedAt?: string | null;
  completedAt?: string | null;
  parentActivityExecutionId?: string | null;
  schedulingActivityExecutionId?: string | null;
  relativeDepth: number;
  branchId?: string | null;
  iterationId?: string | null;
  outcomeNames: string[];
  bookmarkCount: number;
  incidentCount: number;
  blockingIncidentCount: number;
  attempt?: ActivityExecutionAttempt | null;
  boundary?: ActivityExecutionBoundary | null;
  metadata: Record<string, string>;
}

export interface ActivityExecutionHierarchyPage {
  root: ActivityExecutionHierarchyRoot;
  committedThroughSequence: number;
  effectiveLimit: number;
  items: ActivityExecutionHierarchyItem[];
  nextCursor?: string | null;
}

export interface ActivityExecutionLayoutNode {
  templateNodeId: string;
  authoredActivityId: string;
  executableNodeId: string;
  x: number;
  y: number;
  width?: number | null;
  height?: number | null;
  additionalProperties?: unknown;
  activityType?: string | null;
  activityTypeVersion?: string | null;
  hasPinnedGeometry: boolean;
}

export interface ActivityExecutionLayoutEndpoint {
  executableNodeId: string;
  port?: string | null;
}

export interface ActivityExecutionLayoutConnection {
  source: ActivityExecutionLayoutEndpoint;
  target: ActivityExecutionLayoutEndpoint;
  vertices?: Array<{ x: number; y: number }> | null;
}

export interface ActivityExecutionLayout {
  activityPresentation?: WorkflowExecutableActivityPresentation[];
  workflowExecutionId: string;
  activityExecutionId: string;
  artifactId: string;
  sourceReferenceId: string;
  selection: string;
  boundaryOrigin: ActivityInvocationOriginSegment[];
  templateHash: string;
  nodes: ActivityExecutionLayoutNode[];
  connections: ActivityExecutionLayoutConnection[];
  nestedBoundaries: Array<{
    activityExecutionId: string;
    executableNodeId: string;
    templateHash: string;
    layoutAvailable: boolean;
  }>;
}

export interface ActivitySchedulingProvenance {
  parentActivityExecutionId?: string | null;
  schedulingActivityExecutionId?: string | null;
  schedulingWorkflowExecutionId?: string | null;
  branchId?: string | null;
  iterationId?: string | null;
  executionPathId?: string | null;
  executionScopeId?: string | null;
  schedulingCause?: string | null;
  metadata: Record<string, string>;
}

export interface ActivityExecutionBookmarkSummary {
  bookmarkId: string;
  resumeTargetId: string;
  stimulusType: string;
  stimulusHash: string;
  createdAt: string;
  expiresAt?: string | null;
  metadata: Record<string, string>;
  payload?: unknown;
}

/** The action applied to an incident, with its provenance (the API's `resolutionOutcome`). */
export interface IncidentResolutionOutcomeSummary {
  actionKind: string;
  appliedAt?: string | null;
  strategy?: { alias: string; version: number } | null;
  systemSource?: string | null;
  metadata?: Record<string, string>;
}

export interface ActivityExecutionIncidentSummary {
  incidentId: string;
  severity: string;
  status: string;
  resolutionOutcome?: IncidentResolutionOutcomeSummary | null;
  failureType: string;
  message: string;
  stackTrace?: string | null;
  exceptionStackTrace?: string | null;
  createdAt: string;
  resolvedAt?: string | null;
  isBlocking: boolean;
  metadata: Record<string, string>;
}

export interface ActivityExecutionInspectionValueSnapshot {
  /** Stable Runtime identifier used by the separately authorized value payload relation. */
  evidenceId?: string | null;
  name: string;
  subject: string;
  captureMode: string;
  captureState?: string | null;
  state?: string | null;
  type?: RuntimeValueTypeDescriptor | null;
  capturedAt: string;
  payload?: unknown;
  snapshot?: DiagnosticSnapshotNode | null;
  captureReason: string;
  isSensitive: boolean;
  metadata: Record<string, string>;
  inputKey?: string | null;
  evaluationId?: string | null;
  evaluationPhase?: string | null;
  evaluationSequence?: number | null;
  /** Compatibility aliases emitted by early Foundation previews. */
  phase?: string | null;
  sequence?: number | null;
  accessState?: string | null;
  access?: string | null;
  failure?: ActivityInputEvaluationFailure | null;
}

export interface ActivityInputEvaluationFailure {
  code?: string | null;
  message?: string | null;
  incidentId?: string | null;
}

export type DiagnosticSnapshotNode =
  | DiagnosticSnapshotNullNode
  | DiagnosticSnapshotScalarNode
  | DiagnosticSnapshotNumberNode
  | DiagnosticSnapshotStringNode
  | DiagnosticSnapshotObjectNode
  | DiagnosticSnapshotArrayNode
  | DiagnosticSnapshotMarkerNode
  | DiagnosticSnapshotPayloadReferenceNode
  | DiagnosticSnapshotUnknownNode;

export interface DiagnosticSnapshotBaseNode {
  kind: string;
  typeName?: string | null;
  displayName?: string | null;
  metadata?: Record<string, string> | null;
}

export interface DiagnosticSnapshotNullNode extends DiagnosticSnapshotBaseNode {
  kind: "null";
}

export interface DiagnosticSnapshotScalarNode extends DiagnosticSnapshotBaseNode {
  kind: "scalar";
  value?: string | number | boolean | null;
}

export interface DiagnosticSnapshotNumberNode extends DiagnosticSnapshotBaseNode {
  kind: "number";
  value?: number | null;
}

export interface DiagnosticSnapshotStringNode extends DiagnosticSnapshotBaseNode {
  kind: "string";
  preview?: string | null;
  length?: number | null;
  truncated?: boolean | null;
}

export interface DiagnosticSnapshotObjectNode extends DiagnosticSnapshotBaseNode {
  kind: "object";
  properties?: DiagnosticSnapshotProperty[] | null;
  truncated?: boolean | null;
}

export interface DiagnosticSnapshotArrayNode extends DiagnosticSnapshotBaseNode {
  kind: "array";
  items?: DiagnosticSnapshotNode[] | null;
  itemCount?: number | null;
  truncated?: boolean | null;
}

export interface DiagnosticSnapshotMarkerNode extends DiagnosticSnapshotBaseNode {
  kind: "redacted" | "truncated" | "unsupported" | "error" | "permissionHidden";
  reason?: string | null;
  omittedCount?: number | null;
  message?: string | null;
  requiredPermission?: string | null;
}

export interface DiagnosticSnapshotPayloadReferenceNode extends DiagnosticSnapshotBaseNode {
  kind: "payloadReference";
  referenceKind?: string | null;
  referenceId?: string | null;
  contentType?: string | null;
  size?: number | null;
  resolution?: {
    canResolve: boolean;
    reason?: string | null;
  } | null;
}

export interface DiagnosticSnapshotUnknownNode extends DiagnosticSnapshotBaseNode {
  kind: string;
  [key: string]: unknown;
}

export interface DiagnosticSnapshotProperty {
  name: string;
  value: DiagnosticSnapshotNode;
}

export interface RuntimeValueTypeDescriptor {
  kind?: string | null;
  id?: string | null;
  schema?: unknown;
  typeName?: string | null;
  displayName?: string | null;
  alias?: string | null;
  isCollection?: boolean | null;
  elementType?: RuntimeValueTypeDescriptor | null;
}

export interface ActivityExecutionStateSummary {
  workflowStateEffects?: string[];
  workflowStateEffectReceipts?: { attemptId: string | null; acceptedAt: string; transition: "Completion" | "Suspension"; kinds: string[] }[];
  executionSequence?: number;
  activityExecutionId: string;
  workflowExecutionId: string;
  executableNodeId: string;
  authoredActivityId: string;
  activityType: string;
  activityTypeVersion: string;
  status: string;
  subStatus?: string | null;
  scheduledAt: string;
  startedAt?: string | null;
  completedAt?: string | null;
  schedulingActivityExecutionId?: string | null;
  parentActivityExecutionId?: string | null;
  branchId?: string | null;
  iterationId?: string | null;
  callStackDepth?: number | null;
  /** Runtime's projected bookmark total; null means the count is unavailable. */
  bookmarkCount?: number | null;
  /** Legacy bookmark identities, used only when the projected count is absent. */
  bookmarkIds?: string[] | null;
  incidentCount?: number | null;
  incidentIds?: string[] | null;
  faultCount?: number;
  aggregateFaultCount?: number;
  /** Outcomes of a completed execution, when the runtime reports them. */
  outcomeNames?: string[] | null;
  /** How the execution was scheduled. `schedulingCause` is "compensation" for a compensation handler. */
  provenance?: ActivityExecutionSchedulingProvenance | null;
  metadata: Record<string, string>;
}

export interface ActivityExecutionSchedulingProvenance {
  parentActivityExecutionId?: string | null;
  schedulingActivityExecutionId?: string | null;
  branchId?: string | null;
  iterationId?: string | null;
  executionPathId?: string | null;
  executionScopeId?: string | null;
  schedulingCause?: string | null;
  metadata?: Record<string, string> | null;
}

export interface IncidentStateSummary {
  incidentId: string;
  workflowExecutionId: string;
  activityExecutionId?: string | null;
  executableNodeId?: string | null;
  severity: string;
  status: string;
  resolutionOutcome?: IncidentResolutionOutcomeSummary | null;
  failureType: string;
  message: string;
  stackTrace?: string | null;
  exceptionStackTrace?: string | null;
  createdAt: string;
  resolvedAt?: string | null;
  isBlocking: boolean;
  metadata: Record<string, string>;
}
