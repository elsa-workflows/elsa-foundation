import "./editorFrame.css";
import "./WorkflowEditor.css";
import type { StudioExpressionEditorEdit } from "@elsa-workflows/studio-sdk";
import type { StudioLinkTarget } from "../shared/StudioLink";
import { LazyDialog } from "../shared/LazyDialog";
import { captureCanvasFocusIntent, type CanvasFocusIntent } from "../canvas/useGraphCanvasInteractions";
import { useShowNode } from "../canvas/useSelectionInView";

import { useWorkflowNativeBlockCommit } from "../blocks/useWorkflowNativeBlockCommit";
import type { GraphAuthoringView } from "../canvas/GraphAuthoringView";
import { presentationScopeFrames } from "../canvas/presentationScopeFrames";
import { NativeBlockCommands } from "../blocks/NativeBlockCommands";
import { nativeBlockWorkflowState } from "../blocks/nativeBlockEditorContext";
import { nextNativeBlockPosition } from "../blocks/nativeBlockPlacement";
import { composeExpressionScopePreservation } from "../expressions/expressionScopePreservation";
import { composePromotionExpressionSupport } from "../blocks/promotionExpressionSupport";
import type { BlockPromotionHost } from "../blocks/BlockPromotionDialog";
import { workflowPromotionState } from "../blocks/blockPromotionHostDocuments";
import { validateWorkflowCandidate } from "../blocks/nativeBlockValidationApi";
import { getWorkflowDefinitionVersion } from "../workflow-model/workflowDesignApi";
import { canonicalJsonValue, lazyComponent, preloadWhenIdle, qualifyStudioBackendPath } from "@elsa-workflows/studio-sdk";
import { copyText, DisclosureFold, StudioAlert, StudioButton, StudioDialog, StudioDialogFooter, StudioEditorPage, StudioEditorWorkspace, StudioShellBreadcrumbs, type OverflowMenuItem, type StudioEditorPageHandle, type StudioEditorSaveState, type StudioEditorTabbedPanel, type StudioEditorWorkspaceHandle } from "@elsa-workflows/studio-ui";
import type { WorkflowEditorDocumentAdapter } from "./WorkflowEditorDocumentAdapter";
import { accepts, useActivityPlacement } from "../canvas/activityPlacement";
import { matchesSearch } from "../canvas/placementGroups";
import { activityPaletteNotice, getActivityPaletteContext, isActivityOfferedInContext } from "../canvas/activityPaletteContext";
import React, { useCallback, useEffect, useId, useMemo, useRef, useState } from "react";
import { ArrowLeft, Boxes, Copy, Download, Flag, PackageOpen, Play, Plus, Send, Sparkles, Upload } from "lucide-react";
import { authSessionEndedEvent, authSessionStartedEvent, expressionEditorSessionEndedEvent, useMay, useStudioWorkspaceTitle, type StudioActivityPropertyEditorContribution, type StudioAssistantRegistry, type StudioEndpointContext, type StudioExpressionEditorContribution, type StudioExpressionToolingClient, type StudioWorkflowDesignerPanelContribution, type StudioWorkflowRunInputEditorContribution, type StudioTestStimulusEditorContribution } from "@elsa-workflows/studio-sdk";
import type { ActivityCatalogItem, ActivityExecutionStateSummary, ActivityNode, ValidationError, WorkflowDraft, WorkflowInput } from "../workflow-model/workflowTypes";
import {
  collectActivityNodeIds,
  createActivityNode,
  readFlowchartStartNodeId,
  setFlowchartStartNode,
  findActivityNode,
  findNodeScopePath,
  getActivityDisplay,
  getChildSlots,
  normalizeActivityStructures,
  planSlotNavigation,
  replaceSlotActivities,
  resolveScope,
  resolveScopeFrames,
  slotCrumbLabel,
  updateActivity,
  type ChildSlot
} from "../workflow-model/workflowAdapter";
import { isPlainRecord } from "../workflow-model/workflowProperties";
import { VariableCreationContext, type VariableCreation } from "../variables/variableCreation";
import { VariableScopeContext, type VariableScope } from "../variables/variableScopeContext";
import { labelActivityMember, useVariableUses } from "../variables/variableUses";
import { workflowVariableScopeId } from "../variables/variableRename";
import { VariableRenameNotice, useVariableRename } from "../variables/VariableRenameNotice";
import {
  indexActivityPresentation,
  resolveActivityLabel,
  updateActivityPresentation
} from "../activities/activityPresentation";
import { buildDraftFromJson } from "../workflow-model/workflowSerialization";
import { WorkflowOrganizationFields } from "../definitions/WorkflowOrganizationFields";
import { WorkflowVersionHistory } from "./WorkflowVersionHistory";
import { jsonLanguageAdapter, studioCodeEditorCode } from "@elsa-workflows/studio-code-editor";
import { WorkflowCodeView } from "./WorkflowCodeView";
import { withWorkflowStartEnabled } from "../workflow-model/workflowStartEditing";
import { getWorkflowStartEnabled } from "../workflow-model/workflowStart";
import { readName } from "../declarations/declarations";
import { useDeclarationOptions } from "../declarations/useDeclarationOptions";
import { WorkflowDataView } from "../declarations/WorkflowDataView";
import { WorkflowPropertiesView } from "./WorkflowPropertiesView";
import { ActivityIconGlyph } from "../activities/activityIconView";
import { assistantUnavailableTitle } from "./constants";

const RanActivityValues = lazyComponent(async () => ({ default: (await import("../test-runs/RanActivityValues")).RanActivityValues }));
const AttachedRunActivityInspector = lazyComponent(async () => ({ default: (await import("../test-runs/AttachedRunActivityInspector")).AttachedRunActivityInspector }));

void ActivityIconGlyph.preload();
import type { CanvasView, WorkflowDesignerPanelContext, WorkflowEditorError, WorkflowEditorOperation, WorkflowErrorInput, WorkflowTestDriveSetupState } from "./editorTypes";
import type { WorkflowNodeActions, WorkflowSlotNavigation } from "../canvas/contexts";
import {
  createNodeId,
  dispatchAiAction,
  describeWorkflowError,
  useAiAction,
  getDraftSignature,
  groupActivityPalette,
  normalizeWorkflowError,
  formatExecutableRunError
} from "./editorHelpers";
import {
  hasNonCollapsedTextSelection,
  isActivityClipboardShortcutBlocked
} from "./clipboard/activityClipboardShortcuts";
import { useUndoShortcuts } from "./useUndoShortcuts";
import { CanvasContextMenu, type CanvasContextMenuTarget } from "./CanvasContextMenu";
import { matchActivityClipboardShortcut } from "./clipboard/duplicateActivities";
import { useActivityClipboard } from "./clipboard/useActivityClipboard";
import { WorkflowAlert, WorkflowErrorDetail } from "../shared/WorkflowAlert";
import { WorkflowActionMessage } from "./WorkflowActionMessage";
import { WorkflowDraftStatus, livePublicationLine } from "./WorkflowDraftStatus";
import { toEditorIssues } from "../validation/validationIssues";
import { StudioLink } from "../shared/StudioLink";
import { ConnectMenu } from "../canvas/graph";
import { ScopeBreadcrumb } from "../canvas/ScopeBreadcrumb";
import { TestRunPanel } from "../test-runs/TestRunPanel";
import { AttachedTestRunControls } from "../test-runs/AttachedTestRunControls";
import { PreviousTestRunNotice } from "../test-runs/PreviousTestRunNotice";
import { RanActivities } from "../test-runs/RanActivities";
import { browseActivityExecutions } from "../runs/runtimeApi";
import { findExecutableGraphNodeId } from "../executables/executableGraph";
import { runActivityLabel } from "../test-runs/runActivityLabel";
import { useTestRunObservation } from "../test-runs/useTestRunObservation";
import { useTestRunRestoration } from "../test-runs/useTestRunRestoration";
import { useTestRunExpired } from "../shared/useHasExpired";
import { usePinnedEditorDocument } from "./usePinnedEditorDocument";
import { useEditorRunCanvas } from "../test-runs/useEditorRunCanvas";
import { useAttachedExecutionSelection } from "../test-runs/useAttachedExecutionSelection";
import { activateWorkflowCanvasNode } from "../canvas/workflowAccessibility";
import { useDraftValidations } from "../validation/useDraftValidations";
import { useExecutableArtifactExport } from "../executables/useExecutableArtifactExport";
import { combineValidationErrors, detectStructuralValidationErrors } from "../validation/draftValidation";
import { useContributionDraftValidation } from "../validation/useContributionDraftValidation";
import {
  collectContributionDraftValidation,
  contributionDraftValidationCollectors
} from "../validation/contributionDraftValidation";
import { createValidationActivityLabels, humanizeValidationErrors } from "../validation/validationActivityLabels";
import { parseValidationErrorPath } from "../validation/validationDiagnostics";
import { usePublicationActions } from "./usePublicationActions";
import { useVersionActions } from "./useVersionActions";
import { WorkflowRunInputDialog } from "../run-workflow/WorkflowRunInputDialog";
import { describeExecutableRunError } from "../run-workflow/executableRunHelpers";
import { notifyPublishedRunOutcome, notifyUnknownRunOutcome, resolvePublishedDefinitionRunTarget, useExecutableWorkflowRun } from "../run-workflow/useExecutableWorkflowRun";
import { LazyWorkflowTestDrivePanel, WorkflowTestDrivePanel, WorkflowTestRunControls } from "../test-runs/lazyTestDriveUi";
import { useDraftHistory } from "./useDraftHistory";
import { editorCommandHistory, forgetRemovedNodes, useWorkflowDocument, type WorkflowDraftRecipe } from "./workflowDocument";
import { useWorkflowCanvas } from "./useWorkflowCanvas";
import { useWorkflowGraphOperationBatch } from "../assistant/useWorkflowGraphOperationBatch";
import { workflowPermissions } from "../shared/workflowPermissions";
import { useWorkflowPersistence } from "./useWorkflowPersistence";
import { useWorkflowActivityDataSelection } from "../expressions/useWorkflowActivityDataSelection";
import { resolveWorkflowActivityCanvasTarget } from "./workflowActivityCanvasTarget";
import { useWorkflowEditorData } from "./useWorkflowEditorData";
import { useDefinitionMetadata } from "./useDefinitionMetadata";
import { useWorkflowUnsavedChanges } from "./useWorkflowUnsavedChanges";
import { useWorkflowOperations } from "./useWorkflowOperations";
import { useDraftEquivalence } from "./useDraftEquivalence";
import { useWorkflowScope } from "./useWorkflowScope";
import { useWorkflowContextBridge } from "../assistant/useWorkflowContextBridge";
import { ActivityPalettePanel } from "../canvas/ActivityPalettePanel";
import { SequenceDesigner } from "../canvas/SequenceDesigner";
import { addCollectionItem, getCollectionSlots, type CollectionSlot } from "../workflow-model/collectionSlots";
import { CompensationScopeDesigner, type CompensationActivityTarget } from "../compensation/CompensationScopeDesigner";
import {
  addCompensationStep,
  compensationStepsSlotId,
  compensationValidationTarget,
  readCompensationSteps,
  updateCompensationStep,
  withCompensationSteps,
  type CompensationStep
} from "../compensation/compensationScope";
import { GraphAuthoringCanvas } from "../canvas/GraphAuthoringCanvas";
import { filterGraphAuthoringContributions } from "../canvas/graphAuthoringContributions";
import { ActivityInspectorNotice, ActivityInspectorSections, activityInspectorTabs, type ActivityInspectorTabId } from "../activity-properties/activityInspectorTabs";
import { executionTabs, useActivityInspection } from "../activity-properties/ActivityExecution";
import { BpmnElementConfiguration, BpmnElementNameField } from "../bpmn/BpmnElementInspector";
import { bpmnPaletteElements } from "../bpmn/bpmnPaletteElements";
import { BpmnNotRunnableNotice } from "../bpmn/BpmnNotRunnableNotice";
import { emptyGraphElements } from "../canvas/graphPaletteElements";
import { bpmnGatewayConversionBlocker, bindBpmnDecision, collectOwnedNodeIds, findBpmnElement, readBpmnElements, readBpmnSequenceFlows, updateBpmnDefaultFlow, updateBpmnElement, updateBpmnFlow } from "../bpmn/bpmnAdapter";
import { bpmnElementTypeLabel, isBpmnDecisionType, bpmnStructureKind, type BpmnElement, type BpmnSequenceFlow } from "../bpmn/bpmnTypes";
import { notifySuccess, useNotificationGuard } from "../shared/notifications";
import { exportBpmnDocument, withDiagramFromLayout } from "../bpmn/bpmnInterchangeApi";
import { SlotEmptyState } from "../canvas/SlotEmptyState";
import { PublicationReviewDialog } from "../publishing/PublicationReviewDialog";
import { useAiProviderAvailability } from "../assistant/useAiProviderAvailability";
import { useActivityAuthoringCapabilities, useFullActivityDefinitionVersion } from "../activity-definitions/activityDesignApi";
import { isHttpEndpointType } from "../test-runs/http/httpTestRequest";
import { PublishedHttpEndpointUrl } from "../activity-properties/PublishedHttpEndpointUrl";
import { InputDrafts, InputDraftsProvider, useUnsavedInputErrors } from "../activity-properties/inputDrafts";
import { useWorkflowEditorSaveCommands } from "./useWorkflowEditorSaveCommands";
import { createLazyExpressionToolingClient } from "../expressions/lazyExpressionToolingClient";
import type { ExpressionToolingCacheIdentity } from "../expressions/expressionToolingClient";
import type { BrowserStorageScope } from "../shared/browserStorageScope";

const SaveWorkflowTemplateDialog = lazyComponent(() => import("../templates/SaveWorkflowTemplateDialog").then(module => ({ default: module.SaveWorkflowTemplateDialog })));

const ActivityVersionChangeDialog = lazyComponent(() =>
  import("./version-change/ActivityVersionChangeDialog").then(module => ({ default: module.ActivityVersionChangeDialog })));
const HttpTestRequestDialog = lazyComponent(() =>
  import("../test-runs/http/HttpTestRequestDialog").then(module => ({ default: module.HttpTestRequestDialog })));

export { PublicationReviewDialog } from "../publishing/PublicationReviewDialog";

import type { WorkflowAssistantController } from "../assistant/workflowAssistant";

export function WorkflowEditor({
  context,
  definitionId,
  requestedPanel,
  documentAdapter,
  ai,
  assistant,
  propertyEditors,
  expressionEditors,
  expressionTooling,
  expressionToolingIdentity,
  storageScope = expressionToolingIdentity,
  runInputEditors,
  testStimulusEditors,
  workflowDesignerPanels,
  autosaveEnabledByDefault,
  operations,
  backTo,
  onBack
}: {
  context: StudioEndpointContext;
  definitionId: string;
  requestedPanel?: "versions" | null;
  documentAdapter?: WorkflowEditorDocumentAdapter;
  ai: StudioAssistantRegistry;
  assistant?: WorkflowAssistantController;
  propertyEditors: StudioActivityPropertyEditorContribution[];
  expressionEditors: StudioExpressionEditorContribution[];
  expressionTooling?: StudioExpressionToolingClient;
  expressionToolingIdentity?: ExpressionToolingCacheIdentity;
  /** The backend and principal whose records in the browser this editor uses; defaults to the expression tooling identity. */
  storageScope?: BrowserStorageScope;
  runInputEditors: StudioWorkflowRunInputEditorContribution[];
  testStimulusEditors: StudioTestStimulusEditorContribution[];
  workflowDesignerPanels: StudioWorkflowDesignerPanelContribution[];
  autosaveEnabledByDefault?: boolean;
  operations?: {publishing:import("@elsa-workflows/studio-sdk").StudioContributionAvailability;testRuns:import("@elsa-workflows/studio-sdk").StudioContributionAvailability};
  /** Where `onBack` leads, when that is not the list. */
  backTo?: StudioLinkTarget;
  onBack(): void;
}) {
  const publicationUnavailableReason = operations?.publishing.state === "unavailable" ? operations.publishing.reason ?? "Publication is unavailable on this backend." : undefined;
  const may = useMay();
  const mayEdit = may(workflowPermissions.manage);
  const mayRunLive = may(workflowPermissions.run);
  // Test runs, and which version is live.
  const mayManagePublications = may(workflowPermissions.publish);
  // Publishing also turns the draft into a version.
  const mayPublish = mayManagePublications && mayEdit;
  const [saveTemplateOpen, setSaveTemplateOpen] = useState(false);
  const [templatesAvailable, setTemplatesAvailable] = useState(false);
  useEffect(() => preloadWhenIdle(studioCodeEditorCode(jsonLanguageAdapter), WorkflowTestDrivePanel, WorkflowTestRunControls, RanActivityValues, AttachedRunActivityInspector, SaveWorkflowTemplateDialog, ActivityVersionChangeDialog, HttpTestRequestDialog), []);
  useEffect(() => {
    let active = true;
    void import("../templates/workflowTemplates").then(module => module.workflowTemplatesPath(context)).then(path => { if (active) setTemplatesAvailable(!!path); }).catch(() => { if (active) setTemplatesAvailable(false); });
    return () => { active = false; };
  }, [context]);
  const expressionEditorSessionScope = useId();
  const [inputDrafts] = useState(() => new InputDrafts());
  const ownedExpressionTooling = useMemo(
    () => expressionToolingIdentity
      ? createLazyExpressionToolingClient(context, expressionToolingIdentity, expressionEditorSessionScope)
      : undefined,
    [context, expressionEditorSessionScope, expressionToolingIdentity]
  );
  const resolvedExpressionTooling = expressionTooling ?? ownedExpressionTooling;
  useEffect(() => {
    if (!resolvedExpressionTooling) return;
    const revoke = () => resolvedExpressionTooling.revokeAuthorization?.();
    const restore = () => resolvedExpressionTooling.restoreAuthorization?.();
    window.addEventListener(authSessionEndedEvent, revoke);
    window.addEventListener(authSessionStartedEvent, restore);
    return () => {
      window.removeEventListener(authSessionEndedEvent, revoke);
      window.removeEventListener(authSessionStartedEvent, restore);
    };
  }, [resolvedExpressionTooling]);
  useEffect(() => () => ownedExpressionTooling?.dispose(), [ownedExpressionTooling]);
  useEffect(() => () => {
    window.dispatchEvent(new CustomEvent(expressionEditorSessionEndedEvent, {
      detail: { scope: expressionEditorSessionScope }
    }));
  }, [expressionEditorSessionScope]);

  // The interdependent draft/scope/selection/test-run cluster now lives in an explicit reducer,
  // so each mutation (below) declares the transition it makes instead of cascading loose setState calls.
  const editableDoc = useWorkflowDocument();
  const { draft: editableDraft, testRun } = editableDoc.state;
  const observation = useTestRunObservation({ context, testRun, onRunViewUpdated: editableDoc.updateTestRunView });
  const restoration = useTestRunRestoration({ context, storageScope, definitionId, draft: editableDraft, testRun, onRestore: editableDoc.startTestRun });
  const testRunExpired = useTestRunExpired(testRun?.view, observation.status);
  const [error, setErrorState] = useState<WorkflowEditorError | null>(null);
  const setError = useCallback((value: WorkflowErrorInput) => setErrorState(normalizeWorkflowError(value)), []);
  const [status, setStatus] = useState("");
  const clearStatus = useCallback(() => setStatus(""), []);
  const notificationScope = useMemo(() => ({ context, definitionId, documentAdapter }), [context, definitionId, documentAdapter]);
  const captureNotificationGuard = useNotificationGuard(notificationScope);
  const publishedRunNotification = useRef<(() => boolean) | null>(null);
  const [operation, setOperation] = useState<WorkflowEditorOperation>("idle");
  const [expandedPaletteCategories, setExpandedPaletteCategories] = useState<Set<string>>(() => new Set());
  const [paletteSearch, setPaletteSearch] = useState("");
  const [activeRightPanelId, setActiveRightPanelId] = useState("inspector");
  const [testDriveSetup, setTestDriveSetup] = useState<WorkflowTestDriveSetupState | null>(null);
  const [testRunView, setTestRunView] = useState<"setup" | "result">("setup");
  const testRunTab = useRef<HTMLDivElement>(null);
  const [runValuesOpen, setRunValuesOpen] = useState(false);
  const [activeInspectorTabId, setActiveInspectorTabId] = useState<ActivityInspectorTabId>("inputs");
  const [canvasView, setCanvasView] = useState<CanvasView>("designer");
  const [httpTestRequestActivityId, setHttpTestRequestActivityId] = useState<string | null>(null);
  const [validationFocus, setValidationFocus] = useState<{ nodeId: string; inputKey: string; request: number } | null>(null);
  const [pendingReviewValidationMessage, setPendingReviewValidationMessage] = useState<string | null>(null);
  const validationFocusRequest = useRef(0);

  const historyCatalog = useRef<ActivityCatalogItem[]>([]);
  const historyView = useRef<GraphAuthoringView>({ frames: [], selectedNodeIds: [], primaryNodeId: null });
  const pendingHistoryView = useRef<(GraphAuthoringView & { focusIntent: CanvasFocusIntent }) | null>(null);
  const historyFocusIntent = useRef<CanvasFocusIntent | null>(null);
  useEffect(() => () => historyFocusIntent.current?.dispose(), []);
  const restoreHistoryDraft = useCallback((snapshot: WorkflowDraft, view?: GraphAuthoringView) => {
    const root = snapshot.state.rootActivity;
    let path = resolveScopeFrames(root, view?.frames ?? editableDoc.state.frames, historyCatalog.current);
    const scope = resolveScope(root, path, historyCatalog.current);
    if (scope?.slot.cardinality === "single") {
      path = planSlotNavigation(path, scope.owner, scope.owner.nodeId, scope.slot, slotCrumbLabel(scope.owner.nodeId, scope.slot), historyCatalog.current)?.frames ?? path;
    }
    const restoredScope = resolveScope(root, path, historyCatalog.current);
    const visible = restoredScope?.slot.mode === "bpmn"
      ? readBpmnElements(restoredScope.owner).map(element => element.elementId)
      : restoredScope?.slot.activities.map(node => node.nodeId) ?? [];
    const selected = view?.selectedNodeIds.filter(id => visible.includes(id)) ?? [];
    const primary = view?.primaryNodeId && selected.includes(view.primaryNodeId) ? view.primaryNodeId : selected.at(-1) ?? null;
    historyFocusIntent.current?.dispose();
    const focusIntent = view ? captureCanvasFocusIntent() : null;
    historyFocusIntent.current = focusIntent;
    pendingHistoryView.current = focusIntent ? { frames: path, selectedNodeIds: selected, primaryNodeId: primary, focusIntent } : null;
    editableDoc.editDraft(() => snapshot);
    editableDoc.navigateToScope(path, primary);
  }, [editableDoc]);
  const { prepareEdit, cancelPreparedEdit, recordEdit, resetHistory, undo, redo, canUndoNow, canRedoNow, flushPendingHistory, acceptSavedDraft, batchHistory, lineageHold } = useDraftHistory({ draft: editableDraft, restoreDraft: restoreHistoryDraft, captureView: () => structuredClone(historyView.current), transitions: editableDoc.state.historyTransitions, onTransitionsCaptured: editableDoc.acknowledgeHistoryTransitions });

  // Draft persistence (serialised save queue + debounced autosave) and the definition data load both live
  // in dedicated hooks; `markSaved`/`reload` let the loader seed the save baseline and reload after promote.
  const { persistedDraft, holdForReview, reviewHeld, saveDraft, flushPendingSave, isSaved, hasUnsavedEdits, saveState, saving, settleSaves, autosaveEnabled, setAutosaveEnabled, setAutosavePaused, markSaved, markUnsaved } = useWorkflowPersistence({ context, documentAdapter, draft: editableDraft, autosaveEnabledByDefault, editDraft: editableDoc.editDraft, onSaveReconciled: acceptSavedDraft, lineageHold });
  const {
    details,
    setDetails,
    refreshCatalog,
    publicationStatus,
    draftEqualToLive,
    reloadPublication,
    catalog,
    paletteCatalog: availablePaletteCatalog,
    recommendedDefinitions,
    activityDescriptors,
    availabilityDiagnostics,
    expressionDescriptors,
    expressionDescriptorStatus,
    descriptorStatus,
    reload,
    reloadExpressionDescriptors
  } = useWorkflowEditorData({ context, definitionId, documentAdapter, resetHistory, loadDraft: editableDoc.loadDraft, markSaved, setError });
  historyCatalog.current = catalog;
  const retryLoad = useCallback(() => {
    void reload().catch(e => setError(describeWorkflowError(e, "Could not load the workflow editor.")));
  }, [reload, setError]);
  const editorDoc = usePinnedEditorDocument({ document: editableDoc, context, definitionId, catalog, mayEdit });
  const { draft, frames, selectedNodeId } = editorDoc.state;
  const commitNativeBlock = useWorkflowNativeBlockCommit(editorDoc, { prepareEdit, recordEdit, cancelPreparedEdit });
  const { loadDraft, editDraft, editDraftAndSelect, select, navigateToScope, resetToRoot, startTestRun } = editorDoc;
  // Debounced metadata saves still belong to the editable definition.
  const { updateDefinitionMeta: updateEditableDefinitionMeta, flushDefinitionMeta, hasPendingDefinitionMeta, metadataUnsaved, metadataFailed } = useDefinitionMetadata({ context, documentAdapter, details, setDetails });
  useStudioWorkspaceTitle(details?.definition?.name, documentAdapter ? "Template" : undefined);
  const updateDefinitionMeta: typeof updateEditableDefinitionMeta = (...args) => { if (editorDoc.canEdit()) updateEditableDefinitionMeta(...args); };

  // Resolve the current scope + selection (designer mode, selected activity, descriptor/availability,
  // scoped-variable analysis) from the raw draft/frames/selection and the loaded catalog + descriptors.
  const {
    catalogByVersion,
    availabilityLookup,
    scopeOwner,
    isUnsupportedDesigner,
    scope,
    selectedNode,
    selectedDescriptor,
    selectedSlots,
    inspectedNode,
    inspectedIsScopeOwner,
    inspectedDescriptor,
    inspectedNodeAvailability,
    inspectedSlots,
    inspectedSupportsScopedVariables,
    scopedVariableAnalysis,
    isFlowchartDesigner,
    isBpmnDesigner,
    selectedBpmnElement,
    canAddActivitiesToCanvas: scopeAllowsAuthoring
  } = useWorkflowScope({ context, draft, frames, selectedNodeId, catalog, activityDescriptors, availabilityDiagnostics });
  const canAddActivitiesToCanvas = scopeAllowsAuthoring && !editorDoc.readOnly;
  const inspectionAvailable = useActivityInspection(context);
  const promotionCapabilities = useActivityAuthoringCapabilities(context);
  const promotionExpressionSupport = useMemo(() => composePromotionExpressionSupport(expressionEditors), [expressionEditors]);
  const elements = isBpmnDesigner ? bpmnPaletteElements : emptyGraphElements;
  const availableDesignerPanels = filterGraphAuthoringContributions(workflowDesignerPanels, "workflow-definition");
  const pageRef = useRef<StudioEditorPageHandle>(null);
  const workspaceRef = useRef<StudioEditorWorkspaceHandle>(null);
  const declarationOptions = useDeclarationOptions(context);
  const showPanel = useCallback((id: string) => {
    setCanvasView("designer");
    setActiveRightPanelId(id);
    workspaceRef.current?.openInspector();
  }, []);
  const switchTestRunView = useCallback((view: "setup" | "result") => {
    // The button that switches leaves with its view.
    if (testRunTab.current?.contains(document.activeElement)) testRunTab.current.focus();
    setTestRunView(view);
  }, []);
  const showTestRun = useCallback((view: "setup" | "result") => {
    switchTestRunView(view);
    showPanel("test-run");
  }, [showPanel, switchTestRunView]);
  const showVersions = useCallback(() => setCanvasView("versions"), []);
  useEffect(() => {
    if (requestedPanel === "versions") showVersions();
  }, [requestedPanel, showVersions]);
  const inspectedCatalogItem = inspectedNode ? catalogByVersion.get(inspectedNode.activityVersionId) : null;
  const inspectedIsHttpEndpoint = !!inspectedNode && isHttpEndpointType(
    inspectedDescriptor?.typeName ?? inspectedCatalogItem?.activityTypeKey);
  const inspectedReusableDefinitionId = inspectedCatalogItem?.activityDefinitionId ?? null;
  const inspectedReusableVersion = useFullActivityDefinitionVersion(
    context,
    inspectedNode?.activityVersionId ?? null,
    Boolean(inspectedReusableDefinitionId)
  );
  const inspectedRecommendationDefinitionId = inspectedReusableVersion.data?.definition.definitionId
    ?? inspectedReusableDefinitionId;
  const inspectedRecommendation = inspectedRecommendationDefinitionId
    ? recommendedDefinitions.find(item => item.definitionId === inspectedRecommendationDefinitionId) ?? null
    : null;

  const paletteContext = useMemo(() => getActivityPaletteContext(
    "workflow-definition", draft?.state.rootActivity, scope?.owner.nodeId, scope?.slot, catalogByVersion
  ), [draft?.state.rootActivity, scope, catalogByVersion]);
  const offered = useMemo(() => availablePaletteCatalog.filter(item => isActivityOfferedInContext(item, paletteContext)), [availablePaletteCatalog, paletteContext]);
  const placement = useActivityPlacement(context, draft?.state.rootActivity, scope?.owner.nodeId, scope?.slot, catalogByVersion, offered);
  const isOfferedActivity = useCallback((activity: ActivityCatalogItem) =>
    isActivityOfferedInContext(activity, paletteContext) && accepts(placement.decisions.get(activity.activityVersionId)),
    [paletteContext, placement.decisions]);
  const paletteCatalog = useMemo(() => offered.filter(isOfferedActivity), [offered, isOfferedActivity]);
  const choicesForSlot = (owner: ActivityNode, slot: ChildSlot) => availablePaletteCatalog.filter(activity => isActivityOfferedInContext(activity,
    getActivityPaletteContext("workflow-definition", draft?.state.rootActivity, owner.nodeId, slot, catalogByVersion)));
  const paletteGroups = useMemo(() => groupActivityPalette(paletteCatalog), [paletteCatalog]);
  const filteredPaletteGroups = useMemo(() => groupActivityPalette(offered.filter(item => matchesSearch(item, paletteSearch))),
    [offered, paletteSearch]);
  const busy = operation !== "idle" || editorDoc.pinned;

  // Draft validation surface (#453): fetch server-derived validations after the draft settles (when the
  // backend advertises the relation), and combine them with the draft's reconciled errors and
  // designer-side structural checks so the editor panel agrees with the promotion gate.
  const draftValidations = useDraftValidations({ context, draft, persistedDraft, enabled: !documentAdapter });
  const [publicationPlacement, setPublicationPlacement] = useState<{ draftId: string; signature: string; errors: ValidationError[] } | null>(null);
  const authoredSignature = draft ? getDraftSignature(draft) : null;
  // Like the server: names, descriptions and places of activities are no difference from what is live.
  const contentEqualToLive = useMemo(() => draftEqualToLive && canonicalJsonValue(draftEqualToLive.state), [draftEqualToLive]);
  const editableContent = useMemo(() => editableDraft && canonicalJsonValue(editableDraft.state), [editableDraft]);
  const draftIsLive = publicationStatus.status === "active" && contentEqualToLive !== null && contentEqualToLive === editableContent;
  const publicationPlacementErrors = publicationPlacement && publicationPlacement.draftId === draft?.id && publicationPlacement.signature === authoredSignature
    ? publicationPlacement.errors : null;
  useEffect(() => {
    setPublicationPlacement(current => current && (current.draftId !== draft?.id || current.signature !== authoredSignature) ? null : current);
  }, [draft?.id, authoredSignature]);
  useEffect(() => {
    if (publicationPlacementErrors) pageRef.current?.showIssues();
  }, [publicationPlacementErrors]);
  const onPublicationPlacementRefused = useCallback((snapshot: WorkflowDraft, errors: ValidationError[]) => {
    setPublicationPlacement({ draftId: snapshot.id, signature: getDraftSignature(snapshot), errors });
  }, []);

  // Executable-artifact export (#493, foundation #1304): available only when the workflow has a
  // published version and the server advertises the export relation, so a runtime-less or older server
  // simply renders no button.
  const executableArtifactExport = useExecutableArtifactExport({ context, definitionId });
  const publishedExecutable = executableArtifactExport.target;
  // Live HTTP requests need only the published runtime artifact; they do not depend on export support.
  const publishedRuntimeExecutable = executableArtifactExport.publishedTarget;
  const publicationActions = usePublicationActions({
    context, definitionId, enabled: !documentAdapter && mayManagePublications, busy, status: publicationStatus, setError,
    onChanged: () => {
      executableArtifactExport.reload();
      return reloadPublication();
    }
  });
  const versionActions = useVersionActions({
    context, enabled: !documentAdapter, busy, draftId: draft?.id, flushPendingSave, isSaved, hasUnsavedEdits, markUnsaved, reload, setAutosavePaused, setOperation, setError
  });
  const publishedRun = useExecutableWorkflowRun({
    context,
    onDispatchStart: () => { setStatus(""); setError(""); },
    onStarted: (_target, result) => {
      if (publishedRunNotification.current?.()) notifyPublishedRunOutcome(details?.definition.name ?? "workflow", result);
    },
    onError: error => {
      if (!publishedRunNotification.current?.()) return;
      const { outcomeUnknown, message } = describeExecutableRunError(error);
      if (outcomeUnknown) notifyUnknownRunOutcome(message);
      else setError(message);
    }
  });
  const runPublishedWorkflow = async () => {
    const canNotify = captureNotificationGuard();
    publishedRunNotification.current = canNotify;
    setError("");
    if (!publishedRuntimeExecutable?.artifactId) return;
    try {
      const target = await resolvePublishedDefinitionRunTarget(context, definitionId);
      if (!canNotify()) return;
      if (!target) {
        setError("No live published version is available to run.");
        return;
      }
      await publishedRun.request(target);
    } catch (error) {
      if (canNotify()) setError(formatExecutableRunError(error));
    }
  };
  const canRunPublished = !!publishedRuntimeExecutable?.artifactId && !busy && !publishedRun.pending && !publishedRun.runningArtifactId;
  const runPublishedTitle = publishedRuntimeExecutable?.artifactId
    ? `Run published version ${details?.definition.publishedVersion ?? "currently published"}. Unpublished draft changes are not included; use Test Run for the draft.`
    : "This workflow has no published version to run";
  const activityLabels = useMemo(
    () => createValidationActivityLabels({
      root: draft?.state.rootActivity,
      presentation: draft?.activityPresentation,
      catalogByVersion
    }),
    [catalogByVersion, draft?.activityPresentation, draft?.state.rootActivity]);
  const structuralValidationErrors = useMemo(
    () => detectStructuralValidationErrors(draft?.state, activityLabels, catalogByVersion),
    [activityLabels, catalogByVersion, draft?.state]);
  const localDraftValidation = useContributionDraftValidation(
    draft?.state.rootActivity,
    propertyEditors,
    expressionEditors,
    catalogByVersion
  );
  const unsavedInputErrors = useUnsavedInputErrors(inputDrafts, draft?.state.rootActivity, catalogByVersion);
  useWorkflowUnsavedChanges({
    draft: { saveState, saving, settleSaves }, metadata: { metadataUnsaved, hasPendingDefinitionMeta, flushDefinitionMeta },
    unsavedInputs: unsavedInputErrors.length > 0,
    subject: documentAdapter ? "template" : "workflow"
  });
  const combinedValidationErrors = useMemo(
    () => humanizeValidationErrors(combineValidationErrors({
      draftErrors: draft?.validationErrors,
      serverErrors: draftValidations.available ? draftValidations.errors : null,
      structuralErrors: structuralValidationErrors,
      publicationErrors: publicationPlacementErrors,
      localErrors: [...localDraftValidation.errors, ...unsavedInputErrors]
    }), activityLabels),
    [activityLabels, draft?.validationErrors, draftValidations.available, draftValidations.errors, localDraftValidation.errors, publicationPlacementErrors, structuralValidationErrors, unsavedInputErrors]);
  const collectLocalValidation = useCallback(async (snapshot: WorkflowDraft) => {
    return collectContributionDraftValidation(
      snapshot.state.rootActivity,
      contributionDraftValidationCollectors(propertyEditors, expressionEditors),
      catalogByVersion
    );
  }, [catalogByVersion, expressionEditors, propertyEditors]);
  const findRisksAction = useAiAction(ai, "assistant.workflows.find-draft-risks");
  const proposeUpdateAction = useAiAction(ai, "assistant.workflows.propose-update");
  const explainVersionAction = useAiAction(ai, "assistant.workflows.explain-version");
  const versionAssistant = useMemo(() => ({ ai, controller: assistant, explainAction: explainVersionAction }), [ai, explainVersionAction, assistant]);
  const aiProviderAvailable = useAiProviderAvailability(ai);

  // The React Flow canvas mirror and every graph interaction (add/drag/connect/splice/delete/auto-layout)
  // live here; it commits edits back into the draft through the document reducer.
  const canvas = useWorkflowCanvas({
    draft,
    scope,
    scopeOwner,
    frames,
    catalog,
    catalogByVersion,
    isUnsupportedDesigner,
    isBpmnDesigner,
    isOfferedActivity,
    elements,
    // A compensation scope's steps change only through its step list, never by a palette drop on the canvas.
    canAddActivitiesToCanvas: canAddActivitiesToCanvas && scope?.slot.id !== compensationStepsSlotId,
    readOnly: editorDoc.readOnly,
    selectedNodeId,
    editDraft,
    editDraftAndSelect,
    select,
    resetToRoot,
    setStatus,
    setError
  });
  const {
    nodes: authoringNodes,
    edges: authoringEdges,
    canvasRef,
    reactFlowInstance,
    setReactFlowInstance,
    queueCanvasNodeFocus,
    onMoveEnd,
    canCreateActivityFromPort,
    connectMenu,
    setConnectMenu,
    edgeActions,
    onNodesChange,
    onEdgesChange,
    onNodesDelete: deleteNodes,
    onEdgesDelete,
    isValidConnection,
    onConnect,
    onConnectStart,
    onConnectEnd,
    onReconnect,
    commitLayout,
    resizeNode,
    canAutoLayout,
    autoLayout,
    onCanvasDragOver,
    onCanvasDragLeave,
    onCanvasDrop,
    openEmptyConnectMenu,
    openAddStepMenu,
    openSequenceInsertMenu,
    insertSequenceActivity,
    moveSequenceActivity,
    onConnectMenuPick,
    onConnectMenuPickElement,
    addActivity,
    onElementClick,
    onElementDragStart,
    onElementDragEnd,
    onElementPointerDown,
    onPaletteClick,
    onPaletteDragStart,
    onPaletteDragEnd,
    onPalettePointerDown
  } = canvas;
  const showNode = useShowNode(canvasRef, reactFlowInstance);
  const runSelection = useAttachedExecutionSelection({ context, attachmentId: JSON.stringify([testRun?.view.testRunId, testRun?.view.artifactId, testRun?.draftSignature]),
    workflowExecutionId: testRun?.view.workflowExecutionId ?? "", nodeId: inspectedNode?.nodeId ?? null,
    observationRevision: observation.revision, canvasOwnerId: scopeOwner?.nodeId, visibleNodeIds: authoringNodes.map(node => node.data.runtimeNodeId ?? node.id), activityCatalog: catalog,
    enabled: Boolean(observation.details && testRun?.snapshot && testRun.endpointContext === context && draft && testRun.draftSignature === getDraftSignature(draft)
      && testRun.view.definitionId === definitionId && testRun.snapshot.definitionId === definitionId) });
  const runScope = runSelection.scopeOf(scopeOwner?.nodeId)?.execution;
  const runCanvas: ReturnType<typeof useEditorRunCanvas> = useEditorRunCanvas({ context, definitionId, testRun, observation, snapshotView: editorDoc.pinned, draftSignature: editableDraft ? getDraftSignature(editableDraft) : "", catalog, nodes: authoringNodes, selectedNodeId,
    ancestorId: runScope?.activityExecutionId, selectedExecution: runSelection.execution, prepared: runSelection.prepared?.canvas,
    onOpenIncident: (incidentId, targetNodeId) => {
      const incident = runCanvas.details?.incidents?.find(item => item.incidentId === incidentId);
      const execution = runCanvas.activities.find(item => item.activityExecutionId === incident?.activityExecutionId);
      const nodeId = targetNodeId ?? (execution ? authoringNodes.find(node => (node.data.runtimeNodeId ?? node.id) === findExecutableGraphNodeId(runCanvas.graph, execution))?.id : null);
      if (execution && nodeId && runCanvas.graph) {
        runSelection.queue(execution, runCanvas.graph, runActivityLabel(runCanvas.graph, catalog), nodeId);
        select(nodeId);
      } else {
        select(nodeId ?? null);
        runSelection.unavailable();
      }
      setRunValuesOpen(true); showTestRun("result");
    } });
  const nodes = useMemo(() => {
    const activities = new Map((scope?.slot.activities ?? (scopeOwner ? [scopeOwner] : [])).map(activity => [activity.nodeId, activity]));
    return runCanvas.nodes.map(node => {
      const activity = activities.get(node.data.runtimeNodeId ?? node.id);
      return activity ? { ...node, data: { ...node.data,
        collectionSlots: getCollectionSlots(activity, catalogByVersion.get(activity.activityVersionId)),
        workflowStartEnabled: getWorkflowStartEnabled(activity, catalogByVersion.get(activity.activityVersionId))
      } } : node;
    });
  }, [catalogByVersion, runCanvas.nodes, scope?.slot.activities, scopeOwner]);
  // Selecting an activity while its run is shown keeps the run in view (#4845). Otherwise it brings the activity itself.
  const revealEditorInspector = () => {
    if (runCanvas.attached) { showPanel(activeRightPanelId === "test-run" && testRunView === "result" ? "test-run" : "inspector"); return; }
    if (activeRightPanelId === "test-run") setActiveRightPanelId("inspector");
    workspaceRef.current?.revealInspector();
  };
  const selectEditorNode = (nodeId: string | null) => {
    select(nodeId);
    if (nodeId) revealEditorInspector();
  };
  const selectEditorNodes = (nodeIds: string[], primaryNodeId?: string | null) => {
    canvas.selectNodes(nodeIds, primaryNodeId);
    if (nodeIds.length) revealEditorInspector();
  };
  const selectedCanvasNodeIds = useMemo(() => {
    const selected = nodes.filter(node => node.selected).map(node => node.id);
    return selected.length > 0 ? selected : (selectedNodeId ? [selectedNodeId] : []);
  }, [nodes, selectedNodeId]);
  historyView.current = { frames, selectedNodeIds: selectedCanvasNodeIds, primaryNodeId: selectedNodeId };
  useEffect(() => {
    const pending = pendingHistoryView.current;
    if (!pending || JSON.stringify(pending.frames.map(frame => [frame.ownerNodeId, frame.slotId])) !== JSON.stringify(frames.map(frame => [frame.ownerNodeId, frame.slotId]))) return;
    if (pending.selectedNodeIds.some(id => !authoringNodes.some(node => node.id === id))) return;
    pendingHistoryView.current = null;
    canvas.selectNodes(pending.selectedNodeIds, pending.primaryNodeId);
    if (pending.primaryNodeId) queueCanvasNodeFocus(pending.primaryNodeId, pending.focusIntent);
    else pending.focusIntent.dispose();
  }, [authoringNodes, canvas, frames, queueCanvasNodeFocus]);

  // History merges edits made in quick succession. A paste, a duplicate and a deletion are commands of their own, so
  // each first records the edits before it and is then recorded at once.
  const editDraftAsCommand = useCallback((recipe: WorkflowDraftRecipe) => {
    flushPendingHistory();
    editDraft(recipe, editorCommandHistory);
  }, [editDraft, flushPendingHistory]);
  const {
    copy: copySelectedActivities,
    paste: pasteCopiedActivities,
    hasCopy: hasCopiedActivities,
    duplicate: duplicateSelectedActivities,
    canDuplicate: canDuplicateActivities
  } = useActivityClipboard({
    resourceKind: "workflow",
    draft,
    frames,
    catalogByVersion,
    selectedNodeIds: selectedCanvasNodeIds,
    // The compensation scope's Steps view is not a slot to paste into: an activity belongs to a step, so it is added
    // through the scope designer.
    disabled: isUnsupportedDesigner || !canAddActivitiesToCanvas || scope?.slot.id === compensationStepsSlotId,
    definitionId,
    editDraft: editDraftAsCommand,
    select: nodeIds => {
      canvas.selectNodes(nodeIds, nodeIds[0]);
      queueCanvasNodeFocus(nodeIds[0]);
    },
    setStatus,
    storageScope
  });

  const onNodesDelete = useCallback((deletedNodes: Parameters<typeof deleteNodes>[0]) => {
    flushPendingHistory();
    deleteNodes(deletedNodes);
  }, [deleteNodes, flushPendingHistory]);
  const deleteCanvasNodes = useCallback((nodeIds: string[]) => {
    const deleted = nodes.filter(node => nodeIds.includes(node.id));
    if (!deleted.length) return;
    onNodesDelete(deleted);
    if (nodes.length === deleted.length) canvasRef.current?.focus({ preventScroll: true });
  }, [nodes, onNodesDelete, canvasRef]);

  const setWorkflowStart = useCallback((nodeId: string, enabled: boolean) => {
    if (!canAddActivitiesToCanvas) return;
    editDraft(({ draft: current }) => current?.state.rootActivity ? {
      ...current,
      state: { ...current.state, rootActivity: updateActivity(current.state.rootActivity, nodeId,
        activity => withWorkflowStartEnabled(activity, catalogByVersion.get(activity.activityVersionId), enabled), catalogByVersion) }
    } : null);
  }, [canAddActivitiesToCanvas, catalogByVersion, editDraft]);


  // Inside a slot (breadcrumb non-empty) whose resolved slot is empty, show a guided picker instead of a
  // blank grid. Root-level empty canvas keeps its own affordances (the flowchart "Add activity" button or
  // the first-drop-becomes-root flow), so this is gated on frames.length > 0. Flowchart-mode scopes are
  // excluded: they are already a full canvas (slot entry descends into containers), so they get the same
  // empty-canvas "Add activity" button as the root instead of the choose-a-container card.
  const insideEmptySlot = !isUnsupportedDesigner
    && !isFlowchartDesigner
    && !isBpmnDesigner
    && frames.length > 0
    && !!scope
    && scope.slot.activities.length === 0
    && nodes.length === 0;

  // SlotEmptyState pick: after the add lands, descend into the picked activity when it is a canvas
  // container — the same view slot entry would choose (a one-node canvas holding a container helps
  // nobody). For leaves the plan only retargets, so addActivity's own selection stands and no
  // navigation happens.
  const pickActivityForEmptySlot = useCallback((activity: ActivityCatalogItem) => {
    const added = addActivity(activity);
    if (!added || !scope || !scopeOwner || frames.length === 0) return;
    const label = frames[frames.length - 1].label;
    const plan = planSlotNavigation(frames, scopeOwner, scopeOwner.nodeId, { ...scope.slot, activities: [added] }, label, catalogByVersion);
    if (plan && plan.frames.length > frames.length) navigateToScope(plan.frames, plan.selectedNodeId);
  }, [addActivity, catalogByVersion, frames, navigateToScope, scope, scopeOwner]);

  // Module-owned reviewed edits use the native document comparison/transaction seam.
  useWorkflowGraphOperationBatch({ draft: editableDraft, details, catalog, document: editorDoc, controller: assistant, holdForReview, reviewHeld, canEdit: editorDoc.canEdit, setStatus, setError, history: batchHistory,
    resourceType: documentAdapter?.assistantResource?.resourceType });

  useEffect(() => {
    if (!draft?.state.rootActivity || catalog.length === 0) return;

    editDraft(({ draft: current }) => {
      if (!current?.state.rootActivity) return null;
      const normalizedRoot = normalizeActivityStructures(current.state.rootActivity, catalogByVersion);
      if (!normalizedRoot || normalizedRoot === current.state.rootActivity) return null;
      const previousNodeIds = collectActivityNodeIds(current.state.rootActivity, catalogByVersion);
      const normalizedNodeIds = collectActivityNodeIds(normalizedRoot, catalogByVersion);
      const removedNodeIds = new Set(
        [...previousNodeIds].filter(nodeId => !normalizedNodeIds.has(nodeId)));

      return {
        ...current,
        ...forgetRemovedNodes(current, removedNodeIds),
        state: {
          ...current.state,
          rootActivity: normalizedRoot
        }
      };
    });
  }, [catalog.length, catalogByVersion, draft?.state.rootActivity, editDraft]);

  // Mirror the live design onto window for the assistant's out-of-band tooling.
  useWorkflowContextBridge({ controller: assistant, clientId: ai.clientId, details, draft, selectedNode, selectedNodeId, selectedDescriptor, inspectedNode, inspectedDescriptor, inspectedIsScopeOwner, catalogByVersion, historical: editorDoc.pinned, validationErrors: combinedValidationErrors,
    assistantResource: documentAdapter?.assistantResource });

  // Memoized so contributed panels get a stable context identity and can bail out of re-renders
  // (React.memo / effect deps) while the editor re-renders for unrelated reasons.
  const panelContext = useMemo<WorkflowDesignerPanelContext | null>(() => {
    if (!details || !draft) return null;
    return {
      definition: details.definition,
      draft,
      catalog,
      currentScopeOwner: scopeOwner,
      frames
    };
  }, [catalog, details, draft, frames, scopeOwner]);

  useEffect(() => {
    setExpandedPaletteCategories(current => {
      let changed = false;
      const next = new Set(current);

      for (const group of paletteGroups) {
        if (!next.has(group.category)) {
          next.add(group.category);
          changed = true;
        }
      }

      return changed ? next : current;
    });
  }, [paletteGroups]);

  // Async toolbar commands (export / save / promote+publish / test run) live in a dedicated hook.
  const {
    exportJson,
    exportExecutableArtifact,
    save,
    preparePublication,
    publicationReview,
    reviewPublication,
    confirmPublication,
    cancelPublication,
    openPublishedExecutable,
    expressionValidationWarning,
    confirmUnavailableExpressionValidation,
    cancelUnavailableExpressionValidation,
    run,
    runTestDrive,
    updateTestDriveResult
  } = useWorkflowOperations({
    context,
    notificationScope,
    draft: editableDraft,
    lineage: lineageHold.lineage,
    details,
    catalog,
    busy,
    publishedExecutable,
    saveDraft,
    flushPendingSave,
    reload,
    startTestRun,
    updateTestRunResult: editorDoc.updateTestRunResult,
    onPublished: executableArtifactExport.reload,
    setOperation,
    setStatus,
    setError,
    showTestRun,
    showVersions,
    setAutosavePaused,
    onPublicationPlacementRefused,
    collectLocalValidation
  });

  // Workflow declaration edits (variables/inputs/outputs) flow through here. Routing them through an in-place
  // draft edit means autosave and undo/redo pick them up automatically — no separate save path.
  const updateDraftState = useCallback((producer: (state: WorkflowDraft["state"]) => WorkflowDraft["state"]) => {
    editDraft(({ draft: current }) => current ? { ...current, state: producer(current.state) } : null);
  }, [editDraft]);

  const applyEditedJson = useCallback((text: string): string | null => {
    if (!draft) return "No draft is loaded.";
    const result = buildDraftFromJson(text, draft);
    if (!result.ok) return result.error;
    loadDraft(result.draft);
    setStatus("Applied workflow JSON.");
    return null;
  }, [draft, loadDraft]);

  const editorRootRef = useRef<HTMLDivElement | null>(null);
  const [canvasMenu, setCanvasMenu] = useState<CanvasContextMenuTarget | null>(null);

  useEffect(() => {
    const handleKeyDown = (event: KeyboardEvent) => {
      if (canvasView !== "designer" || editorDoc.readOnly) return;
      const clipboardShortcut = matchActivityClipboardShortcut(event);
      if (canvasMenu) {
        // The browser has its own Ctrl+D.
        if (clipboardShortcut) event.preventDefault();
        return;
      }
      if (clipboardShortcut === "copy") {
        if (isActivityClipboardShortcutBlocked(event, editorRootRef.current)) return;
        if (hasNonCollapsedTextSelection()) return;
        if (copySelectedActivities()) event.preventDefault();
        return;
      }
      if (clipboardShortcut === "paste") {
        if (isActivityClipboardShortcutBlocked(event, editorRootRef.current)) return;
        if (pasteCopiedActivities()) event.preventDefault();
        return;
      }
      if (clipboardShortcut === "duplicate") {
        if (isActivityClipboardShortcutBlocked(event, editorRootRef.current)) return;
        if (duplicateSelectedActivities()) event.preventDefault();
      }
    };

    window.addEventListener("keydown", handleKeyDown, true);
    return () => window.removeEventListener("keydown", handleKeyDown, true);
  }, [canvasMenu, canvasView, copySelectedActivities, duplicateSelectedActivities, editorDoc.readOnly, pasteCopiedActivities]);

  useUndoShortcuts(canvasView === "designer" && !editorDoc.readOnly, undo, redo);

  // Enter a slot from the inspector list or a canvas slot badge, along the planned frame path: a slot
  // holding a single canvas container is descended THROUGH (the canvas shows the container's contents),
  // a slot holding a single leaf lands with the leaf selected, and slots of the current scope owner
  // retarget the last frame. A null plan means the root slot is no longer declared.
  const enterSlotScope = useCallback((ownerNodeId: string, slot: ChildSlot, label: string) => {
    const plan = planSlotNavigation(frames, scopeOwner, ownerNodeId, slot, label, catalogByVersion);
    if (plan) navigateToScope(plan.frames, plan.selectedNodeId);
  }, [catalogByVersion, frames, navigateToScope, scopeOwner]);

  // Assign or replace the activity of a single-cardinality slot, then navigate the same way slot entry
  // would: inside a just-assigned container's canvas, or landing on a just-assigned leaf selected.
  const replaceSlotActivity = useCallback((ownerNodeId: string, slot: ChildSlot, label: string, activity: ActivityCatalogItem) => {
    const replaced = slot.activities.length > 0;
    const next = createActivityNode(activity, createNodeId(activity));
    editDraft(({ draft: current }) => {
      const rootActivity = current?.state.rootActivity;
      if (!current || !rootActivity) return null;
      return {
        ...current,
        ...forgetRemovedNodes(current, slot.activities.reduce(
          (nodeIds, oldActivity) => collectOwnedNodeIds(oldActivity, catalogByVersion, nodeIds),
          new Set<string>())),
        state: {
          ...current.state,
          rootActivity: updateActivity(rootActivity, ownerNodeId, owner => replaceSlotActivities(owner, slot, [next]), catalogByVersion)
        }
      };
    });
    const plan = planSlotNavigation(frames, scopeOwner, ownerNodeId, { ...slot, activities: [next] }, label, catalogByVersion);
    if (plan) navigateToScope(plan.frames, plan.selectedNodeId);
    setError("");
    setStatus(replaced ? `Replaced ${slot.label} content` : `Assigned ${getActivityDisplay(activity)} to ${slot.label}`);
  }, [catalogByVersion, editDraft, frames, navigateToScope, scopeOwner, setError]);

  // Canvas slot badges navigate into their slot (matching the run viewer), wired through a context so
  // node data identity stays stable across drag re-renders. Null (static badges) for the
  // unsupported-designer placeholder, whose node IS the scope owner and has no navigable frame.
  const slotNavigation = useMemo<WorkflowSlotNavigation | null>(() => {
    if (isUnsupportedDesigner) return null;
    return (ownerNodeId, ownerLabel, slot) => enterSlotScope(ownerNodeId, slot, slotCrumbLabel(ownerLabel, slot));
  }, [enterSlotScope, isUnsupportedDesigner]);

  const updateSelectedActivity = useCallback((activity: ActivityNode, edit?: StudioExpressionEditorEdit) => {
    editDraft(({ draft: current }) => {
      const rootActivity = current?.state.rootActivity;
      if (!current || !rootActivity) return null;
      const previous = findActivityNode(rootActivity, activity.nodeId, catalogByVersion);
      const kept = collectOwnedNodeIds(activity, catalogByVersion, new Set<string>());
      const removed = previous
        ? new Set([...collectOwnedNodeIds(previous, catalogByVersion, new Set<string>())].filter(nodeId => !kept.has(nodeId)))
        : new Set<string>();
      return {
        ...current,
        ...forgetRemovedNodes(current, removed),
        state: {
          ...current.state,
          rootActivity: updateActivity(rootActivity, activity.nodeId, () => activity, catalogByVersion)
        }
      };
    }, edit && edit.origin !== "input" ? { before: edit.before, after: edit.after } : undefined);
  }, [catalogByVersion, editDraft]);

  const updateSelectedStructure = useCallback((activity: ActivityNode) => {
    flushPendingHistory();
    updateSelectedActivity(activity);
  }, [flushPendingHistory, updateSelectedActivity]);

  const addCollectionSlotItem = useCallback((ownerNodeId: string, collection: CollectionSlot) => {
    if (!canAddActivitiesToCanvas) return;
    flushPendingHistory();
    editDraft(({ draft: current }) => current?.state.rootActivity ? {
      ...current,
      state: { ...current.state, rootActivity: updateActivity(current.state.rootActivity, ownerNodeId, owner => {
        const live = getCollectionSlots(owner, catalogByVersion.get(owner.activityVersionId)).find(candidate => candidate.property === collection.property);
        return live ? addCollectionItem(owner, live) : owner;
      }, catalogByVersion) }
    } : null);
    select(nodes.find(node => node.id === ownerNodeId || node.data.runtimeNodeId === ownerNodeId)?.id ?? ownerNodeId);
    setActiveInspectorTabId("slots");
    showPanel("inspector");
  }, [flushPendingHistory, canAddActivitiesToCanvas, catalogByVersion, editDraft, nodes, select, showPanel]);

  const updateSelectedPresentation = useCallback((
    presentation: { displayName?: string | null; description?: string | null }
  ) => {
    const nodeId = inspectedNode?.nodeId;
    if (!nodeId) return;
    editDraft(({ draft: current }) => current
      ? {
          ...current,
          activityPresentation: updateActivityPresentation(
            current.activityPresentation ?? [],
            nodeId,
            presentation)
        }
      : null);
  }, [editDraft, inspectedNode?.nodeId]);

  // Rewrites the current scope owner's BPMN payload through `apply` (inspector edits for pure
  // elements and their outbound sequence flows).
  const updateScopeOwnerBpmnPayload = useCallback((apply: (owner: ActivityNode) => ActivityNode) => {
    const ownerNodeId = scopeOwner?.nodeId;
    if (!ownerNodeId) return;
    editDraft(({ draft: current }) => {
      const rootActivity = current?.state.rootActivity;
      if (!current || !rootActivity) return null;
      return {
        ...current,
        state: {
          ...current.state,
          rootActivity: updateActivity(rootActivity, ownerNodeId, apply, catalogByVersion)
        }
      };
    });
  }, [catalogByVersion, editDraft, scopeOwner?.nodeId]);

  // A compensation scope's designer edits the owner's steps directly, as the BPMN canvas edits its payload.
  const isCompensationScopeCanvas = scope?.slot.id === compensationStepsSlotId;
  const [compensationPick, setCompensationPick] = useState<{ target: CompensationActivityTarget; clientX: number; clientY: number } | null>(null);
  const updateCompensationSteps = useCallback((edit: (steps: CompensationStep[]) => CompensationStep[], nextStatus: string, selectNodeId?: string) => {
    const ownerNodeId = scopeOwner?.nodeId;
    if (!ownerNodeId) return;
    const recipe = ({ draft: current }: { draft: WorkflowDraft | null }) => {
      const rootActivity = current?.state.rootActivity;
      if (!current || !rootActivity) return null;
      // The edit runs against the scope as it is in this draft, not as it was when the designer rendered.
      const owner = findActivityNode(rootActivity, ownerNodeId, catalogByVersion);
      if (!owner) return null;
      const nextOwner = withCompensationSteps(owner, edit(readCompensationSteps(owner)));
      // Deleting a step, removing a compensation or replacing an activity drops nodes: forget their layout and
      // presentation records, as replacing a slot activity does.
      const kept = collectOwnedNodeIds(nextOwner, catalogByVersion, new Set<string>());
      const removed = new Set([...collectOwnedNodeIds(owner, catalogByVersion, new Set<string>())].filter(nodeId => !kept.has(nodeId)));
      return {
        ...current,
        ...forgetRemovedNodes(current, removed),
        state: {
          ...current.state,
          rootActivity: updateActivity(rootActivity, ownerNodeId, () => nextOwner, catalogByVersion)
        }
      };
    };
    if (selectNodeId) editDraftAndSelect(recipe, selectNodeId);
    else editDraft(recipe);
    setStatus(nextStatus);
  }, [catalogByVersion, editDraft, editDraftAndSelect, scopeOwner?.nodeId]);
  const pickCompensationActivity = useCallback((activity: ActivityCatalogItem) => {
    const pick = compensationPick;
    setCompensationPick(null);
    if (!pick || !scopeOwner) return;
    const node = createActivityNode(activity, createNodeId(activity));
    const label = getActivityDisplay(activity);
    const { target } = pick;
    if (target.kind === "new-step") {
      updateCompensationSteps(steps => addCompensationStep(steps, target.index, node), `Added step ${label}`, node.nodeId);
    } else if (target.kind === "step-activity") {
      updateCompensationSteps(steps => updateCompensationStep(steps, target.index, { activity: node }), `Set ${label} as the step's activity`, node.nodeId);
    } else {
      const stepName = readCompensationSteps(scopeOwner)[target.index]?.name || `step ${target.index + 1}`;
      updateCompensationSteps(steps => updateCompensationStep(steps, target.index, { compensation: node }), `${label} now undoes ${stepName}`, node.nodeId);
    }
  }, [compensationPick, scopeOwner, updateCompensationSteps]);
  // On the compensation scope's canvas, a palette click adds a new last step with that activity.
  const addCompensationStepFromPalette = useCallback((activity: ActivityCatalogItem) => {
    if (!canAddActivitiesToCanvas || isUnsupportedDesigner) return;
    const node = createActivityNode(activity, createNodeId(activity));
    setCompensationPick(null);
    updateCompensationSteps(steps => addCompensationStep(steps, steps.length, node), `Added step ${getActivityDisplay(activity)}`, node.nodeId);
  }, [canAddActivitiesToCanvas, isUnsupportedDesigner, updateCompensationSteps]);

  // A start node is a Flowchart concept; a Sequence runs in authored order and has none.
  const isFlowchartScope = scope?.slot.mode === "flowchart";
  // The Flowchart start node is authored, not positional: this is the only writer besides the
  // normalizer's auto-assignment, so an operator can move the start (e.g. onto a trigger added later)
  // instead of being told at publish time that a node is unreachable.
  const flowchartStartNodeId = isFlowchartScope ? readFlowchartStartNodeId(scopeOwner) : null;
  const setStartNode = useCallback((nodeId: string) => {
    const ownerNodeId = scopeOwner?.nodeId;
    if (!ownerNodeId || !isFlowchartScope) return;
    editDraft(({ draft: current }) => {
      const rootActivity = current?.state.rootActivity;
      if (!current || !rootActivity) return null;
      return {
        ...current,
        state: {
          ...current.state,
          rootActivity: updateActivity(
            rootActivity,
            ownerNodeId,
            owner => setFlowchartStartNode(owner, nodeId),
            catalogByVersion)
        }
      };
    });
    setStatus("Start node updated.");
  }, [catalogByVersion, editDraft, isFlowchartScope, scopeOwner?.nodeId, setStatus]);

  const nodeActions = useMemo<WorkflowNodeActions | null>(() => {
    if (isUnsupportedDesigner || isBpmnDesigner || !canAddActivitiesToCanvas) return null;
    return {
      selectedNodeCount: selectedCanvasNodeIds.length,
      canAddAfter: canCreateActivityFromPort,
      addAfter: (nodeId, portName, anchor) => {
        if (selectedCanvasNodeIds.length !== 1 || selectedCanvasNodeIds[0] !== nodeId) return;
        openAddStepMenu(anchor, { nodeId, handleId: portName });
      },
      duplicate: canDuplicateActivities ? nodeId => { duplicateSelectedActivities([nodeId]); } : undefined,
      delete: nodeId => deleteCanvasNodes([nodeId]),
      setWorkflowStart,
      setAsStartNode: isFlowchartScope ? setStartNode : undefined
    };
  }, [
    canAddActivitiesToCanvas,
    canCreateActivityFromPort,
    canDuplicateActivities,
    deleteCanvasNodes,
    duplicateSelectedActivities,
    isBpmnDesigner,
    isFlowchartScope,
    isUnsupportedDesigner,
    openAddStepMenu,
    selectedCanvasNodeIds,
    setStartNode,
    setWorkflowStart
  ]);

  // Without editing there is nothing to offer, and an open menu holds back the shortcuts.
  if (canvasMenu && !nodeActions) setCanvasMenu(null);

  /** A right-click on one of several selected activities is about all of them. */
  const openCanvasMenu = (event: { preventDefault(): void; clientX: number; clientY: number }, nodeId: string | null) => {
    event.preventDefault();
    const at = { x: event.clientX, y: event.clientY };
    // The menu, and the activity picker after it, lead the focus back to where it was.
    if (!nodeId) canvasRef.current?.focus({ preventScroll: true });
    if (nodeId && !selectedCanvasNodeIds.includes(nodeId)) select(nodeId);
    setCanvasMenu(nodeId ? { ...at, kind: "activities", nodeId } : { ...at, kind: "canvas" });
  };
  const menuNodeIndex = canvasMenu?.kind === "activities" ? nodes.findIndex(node => node.id === canvasMenu.nodeId) : -1;
  const menuNode = nodes[menuNodeIndex];
  const nextPorts = menuNode?.data.sourcePorts.filter(port => !port.missing) ?? [];
  const addActivityFromCanvasMenu = () => {
    const anchor = { clientX: canvasMenu!.x, clientY: canvasMenu!.y };
    const nodeId = canvasMenu!.kind === "activities" ? canvasMenu!.nodeId : null;
    if (scope?.slot.mode === "sequence") openSequenceInsertMenu(nodeId ? menuNodeIndex + 1 : nodes.length, anchor);
    else if (nodeId) {
      if (nextPorts.length > 1) setCanvasMenu({ kind: "outcomes", nodeId, ports: nextPorts, x: anchor.clientX, y: anchor.clientY });
      else nodeActions!.addAfter(nodeId, nextPorts[0].name, anchor);
    }
    else openEmptyConnectMenu(anchor);
  };

  const updateSelectedBpmnElement = useCallback((elementId: string, patch: Partial<BpmnElement>) =>
    updateScopeOwnerBpmnPayload(owner => updateBpmnElement(owner, elementId, patch)), [updateScopeOwnerBpmnPayload]);

  const updateSelectedBpmnFlow = useCallback((flowId: string, patch: Partial<BpmnSequenceFlow>) =>
    updateScopeOwnerBpmnPayload(owner => updateBpmnFlow(owner, flowId, patch)), [updateScopeOwnerBpmnPayload]);

  const setSelectedBpmnDefaultFlow = useCallback((sourceElementId: string, flowId: string | null) =>
    updateScopeOwnerBpmnPayload(owner => updateBpmnDefaultFlow(owner, sourceElementId, flowId)), [updateScopeOwnerBpmnPayload]);

  const selectedBpmnElementFlows = useMemo(() =>
    selectedBpmnElement && scopeOwner
      ? readBpmnSequenceFlows(scopeOwner).filter(flow => flow.sourceRef === selectedBpmnElement.elementId)
      : [], [scopeOwner, selectedBpmnElement]);

  const bpmnFlowTargetLabel = useCallback((flow: BpmnSequenceFlow) => {
    const target = findBpmnElement(scopeOwner, flow.targetRef);
    return target ? target.name?.trim() || bpmnElementTypeLabel(target) : flow.targetRef;
  }, [scopeOwner]);
  const decisionCatalogItem = paletteCatalog.find(item => isBpmnDecisionType(item.activityTypeKey));
  const addBpmnDecision = () => {
    if (editorDoc.readOnly || !selectedBpmnElement || !decisionCatalogItem) return;
    const decision = createActivityNode(decisionCatalogItem, createNodeId(decisionCatalogItem));
    updateScopeOwnerBpmnPayload(current => bindBpmnDecision(current, selectedBpmnElement.elementId, decision));
  };
  const bpmnInspectorProps = selectedBpmnElement ? {
    element: selectedBpmnElement,
    outboundFlows: selectedBpmnElementFlows,
    onChangeElement: updateSelectedBpmnElement,
    onChangeFlow: updateSelectedBpmnFlow,
    onSetDefaultFlow: setSelectedBpmnDefaultFlow,
    targetLabelFor: bpmnFlowTargetLabel,
    readOnly: editorDoc.readOnly,
    isDecision: isBpmnDecisionType(selectedNode ? catalogByVersion.get(selectedNode.activityVersionId)?.activityTypeKey : undefined),
    conversionBlockedReason: bpmnGatewayConversionBlocker(scopeOwner, selectedBpmnElement),
    onAddDecision: decisionCatalogItem ? addBpmnDecision : undefined
  } : null;

  // BPMN XML interchange (root scope of a BPMN workflow only): export downloads the root with the
  // canvas layout stamped into BPMNDI; import replaces the root's structure with the converted
  // document (keeping the root's node/version identity) and positions the canvas from its DI.
  const isBpmnRoot = draft?.state.rootActivity?.structure?.kind === bpmnStructureKind;
  const canUseBpmnInterchange = isBpmnRoot && frames.length === 0;
  const bpmnFileInputRef = useRef<HTMLInputElement | null>(null);
  const [bpmnImportFile, setBpmnImportFile] = useState<File | null>(null);

  const exportBpmn = useCallback(async () => {
    const rootActivity = draft?.state.rootActivity;
    if (!rootActivity) return;
    const canNotify = captureNotificationGuard();
    try {
      const xml = await exportBpmnDocument(context, withDiagramFromLayout(rootActivity, draft.layout, draft.activityPresentation));
      const blob = new Blob([xml], { type: "application/xml" });
      const url = URL.createObjectURL(blob);
      const anchor = document.createElement("a");
      anchor.href = url;
      anchor.download = `${details?.definition?.name || "workflow"}.bpmn`;
      anchor.click();
      URL.revokeObjectURL(url);
      if (canNotify.isOwned()) setError("");
      if (canNotify()) notifySuccess("Exported BPMN 2.0 XML.");
    } catch (error) {
      if (canNotify.isOwned()) { setStatus(""); setError(error instanceof Error ? error.message.startsWith("BPMN export was refused") ? error.message : `BPMN export failed. ${error.message}` : "BPMN export failed."); }
    }
  }, [captureNotificationGuard, context, details?.definition?.name, draft, setError, setStatus]);

  const { versionChange, openVersionChange, cancelVersionChange, applyVersionChange, saveFromToolbar } = useWorkflowEditorSaveCommands({
    draft, canEdit: editorDoc.canEdit, lineage: lineageHold.lineage, saveDraft, loadDraft, save, flushDefinitionMeta,
    setAutosavePaused, setError, recommendation: inspectedRecommendation
  });

  // Use the owning scope and visible canvas ID, including activities bound to BPMN elements.
  const navigateToActivity = useCallback((nodeId: string | null) => {
    if (!nodeId) return;
    const currentRoot = draft?.state.rootActivity;
    if (!currentRoot) return;
    const target = resolveWorkflowActivityCanvasTarget(currentRoot, nodeId, activity => {
      const item = catalogByVersion.get(activity.activityVersionId);
      return item ? getActivityDisplay(item) : activity.nodeId;
    }, catalogByVersion);
    if (!target) return;
    navigateToScope(target.frames, target.canvasNodeId);
    showPanel("inspector");
    return target.canvasNodeId;
  }, [draft?.state.rootActivity, catalogByVersion, showPanel, navigateToScope]);

  // "Go to" for a validation error: a compensation scope row's path selects that row's activity inside the scope.
  const goToValidationNode = useCallback((nodeId: string, path?: string) => {
    const currentRoot = draft?.state.rootActivity;
    const scope = currentRoot ? findActivityNode(currentRoot, nodeId, catalogByVersion) : null;
    const compensationTarget = compensationValidationTarget(scope, path);
    const targetNodeId = compensationTarget ?? nodeId;
    const targetPath = parseValidationErrorPath(path);
    setActiveInspectorTabId("inputs");
    if (!compensationTarget && targetPath.bag === "inputs" && targetPath.referenceKey) {
      setValidationFocus({ nodeId: targetNodeId, inputKey: targetPath.referenceKey, request: ++validationFocusRequest.current });
    }
    const canvasNodeId = navigateToActivity(targetNodeId);
    // The user can have moved the canvas away from the activity.
    if (canvasNodeId) showNode(canvasNodeId);
  }, [draft?.state.rootActivity, catalogByVersion, showNode, navigateToActivity]);

  // Spec 1222 FR-021/FR-022: a committed variable rename updates the scripts that read the variable and lists the
  // references to repair by hand. Container variables are renamed in the inspector (scope = the inspected node); the
  // Variables tab re-provides the workflow scope.
  const variableRename = useVariableRename({ context, state: draft?.state, catalog: catalogByVersion, updateState: updateDraftState });
  const variableRenameLabel = useCallback((nodeId: string, inputKey: string) =>
    labelActivityMember({ nodeId, key: inputKey }, draft?.state.rootActivity, draft?.activityPresentation, catalogByVersion),
  [draft?.state.rootActivity, draft?.activityPresentation, catalogByVersion]);
  const variableUses = useVariableUses({ context, state: draft?.state, presentation: draft?.activityPresentation, catalog: catalogByVersion });
  const variableScopeFor = (scopeId: string): VariableScope | null =>
    documentAdapter ? null : { scopeId, onVariableRenamed: variableRename.onVariableRenamed, uses: variableUses };
  const variableCreation: VariableCreation | null = documentAdapter || editorDoc.readOnly || !draft ? null : {
    options: declarationOptions,
    names: (draft.state.variables ?? []).filter(isPlainRecord).map(readName),
    add: variable => updateDraftState(state => ({ ...state, variables: [...state.variables ?? [], variable] }))
  };
  // Selects the activity and moves focus into the flagged input's editor once the inspector shows it. An input the
  // inspector does not list (a structure-owned one, such as a Switch case condition) leaves focus on the activity.
  const goToRenamedReference = useCallback((nodeId: string, inputKey: string) => {
    navigateToActivity(nodeId);
    setActiveInspectorTabId("inputs");
    const label = variableRenameLabel(nodeId, inputKey).input;
    let attempts = 0;
    const focusInput = () => {
      const row = [...(editorRootRef.current?.querySelectorAll<HTMLElement>(".wf-property-row") ?? [])]
        .find(candidate => candidate.getAttribute("aria-label") === `${label} property`);
      const target = row && [...row.querySelectorAll<HTMLElement>("button, input, textarea, select, [contenteditable='true']")]
        .find(element => !element.closest(".wf-property-row-header, .wf-syntax-picker") && !element.matches(":disabled"));
      if (target) target.focus();
      else if (++attempts < 30) requestAnimationFrame(focusInput);
    };
    requestAnimationFrame(focusInput);
  }, [navigateToActivity, variableRenameLabel]);
  // Dismissing removes the focused button; focus returns to the editor view tabs rather than the page.
  const dismissVariableRename = useCallback(() => {
    variableRename.dismiss();
    editorRootRef.current?.querySelector<HTMLElement>("[role='tab'][aria-selected='true']")?.focus();
  }, [variableRename]);
  const locatablePublicationValidation = useCallback((message: string) => {
    const matches = combinedValidationErrors.filter(error => error.message === message);
    if (matches.length !== 1) return null;
    const path = parseValidationErrorPath(matches[0].path);
    const root = draft?.state.rootActivity;
    return path.nodeId && root && findActivityNode(root, path.nodeId, catalogByVersion)
      ? matches[0]
      : null;
  }, [catalogByVersion, combinedValidationErrors, draft?.state.rootActivity]);

  const openValidationIssueFromReview = useCallback((message: string) => {
    if (!locatablePublicationValidation(message)) return;
    setPendingReviewValidationMessage(message);
    cancelPublication();
  }, [cancelPublication, locatablePublicationValidation]);

  useEffect(() => {
    if (publicationReview || pendingReviewValidationMessage == null) return;
    const error = locatablePublicationValidation(pendingReviewValidationMessage);
    setPendingReviewValidationMessage(null);
    if (!error) return;
    const path = parseValidationErrorPath(error.path);
    if (path.nodeId) goToValidationNode(path.nodeId, error.path ?? undefined);
  }, [goToValidationNode, locatablePublicationValidation, pendingReviewValidationMessage, publicationReview]);

  // Choose data on ordinary activity inputs of an executable workflow draft, including BPMN-bound activities.
  const activityDataSelection = useWorkflowActivityDataSelection({
    context,
    enabled: !documentAdapter,
    draft,
    persistedDraft,
    saving,
    catalogByVersion,
    validationErrors: combinedValidationErrors,
    revealActivity: navigateToActivity
  });

  const togglePaletteCategory = (category: string) => {
    setExpandedPaletteCategories(current => {
      const next = new Set(current);
      if (next.has(category)) {
        next.delete(category);
      } else {
        next.add(category);
      }
      return next;
    });
  };

  const currentTestRun = draft && testRun?.draftSignature === getDraftSignature(draft) ? testRun.view : null;
  const renderedTestRun = testRun?.view ?? null;
  // ADR 0040's equivalence signal: a test run resolving to a published artifact id proves the current
  // draft is behaviorally identical to that published version. Above the loading return — hooks must
  // run on every render.
  const publishedEquivalent = useDraftEquivalence(context, definitionId, currentTestRun);

  const subject = documentAdapter ? "template" : "workflow";
  const breadcrumbs = <StudioShellBreadcrumbs
    items={[backTo ?? (documentAdapter ? { href: "/workflows/templates", label: "Templates" } : { href: "/workflows/definitions", label: "Definitions" })]}
    renderLink={item => <StudioLink href={item.href} onClick={event => {
      if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
      event.preventDefault();
      onBack();
    }}>{item.label}</StudioLink>} />;

  if (!details || !draft) {
    return <StudioEditorPage title={details?.definition.name ?? (documentAdapter ? "Template" : "Workflow")} subject={subject} breadcrumbs={breadcrumbs}
      loading={!details && !error} error={error?.message ?? (details ? `This ${subject} has no draft to edit.` : null)} onRetry={retryLoad} />;
  }

  // The inspected node is either a canvas node (labelled by its node data) or the scope owner, which
  // has no node on its own canvas — fall back to its catalog display name.
  const presentationByNodeId = indexActivityPresentation(draft.activityPresentation);
  const visibleFrames = presentationScopeFrames(draft.state.rootActivity, frames, catalogByVersion, draft.activityPresentation);
  // Keep raw editor text: normalizing here removes a space before the next word is typed.
  const inspectedPresentation = inspectedNode
    ? draft.activityPresentation?.find(record => record.nodeId === inspectedNode.nodeId)
    : undefined;
  const inspectedLabel = inspectedNode
    ? (nodes.find(node => node.id === inspectedNode.nodeId)?.data.label
      ?? resolveActivityLabel(
        inspectedPresentation,
        inspectedCatalogItem,
        inspectedCatalogItem?.activityTypeKey ?? inspectedNode.activityVersionId))
    : "";

  const openWorkflowRun = (workflowExecutionId: string) => {
    window.history.pushState({}, "", qualifyStudioBackendPath(`/workflows/instances/${encodeURIComponent(workflowExecutionId)}`));
    window.dispatchEvent(new PopStateEvent("popstate"));
  };
  const palette = {
    title: elements.length ? "Elements" : "Activities",
    content: <ActivityPalettePanel
      paletteSearch={paletteSearch}
      onSearchChange={setPaletteSearch}
      groups={filteredPaletteGroups}
      placement={placement}
      elements={elements}
      disabled={!canAddActivitiesToCanvas}
      onElementClick={element => { onElementClick(element); workspaceRef.current?.showCanvas(); }}
      onElementDragStart={onElementDragStart}
      onElementDragEnd={onElementDragEnd}
      onElementPointerDown={onElementPointerDown}
      expandedCategories={expandedPaletteCategories}
      onToggleCategory={togglePaletteCategory}
      onActivityClick={activity => {
        if (isCompensationScopeCanvas) addCompensationStepFromPalette(activity);
        else onPaletteClick(activity);
        workspaceRef.current?.showCanvas();
      }}
      onActivityDragStart={onPaletteDragStart}
      onActivityDragEnd={onPaletteDragEnd}
      onActivityPointerDown={onPalettePointerDown}
    />
  };
  const returnToEditing = () => { editorDoc.returnToEditing(); runCanvas.detach(); setActiveRightPanelId("inspector"); };
  /** Opens the scope of an activity that ran and selects it there. */
  const goToRanActivity = (execution: ActivityExecutionStateSummary, enter: boolean) => {
    const nodeId = findExecutableGraphNodeId(runCanvas.graph, execution);
    if (!nodeId) return;
    const root = draft.state.rootActivity;
    const node = root && enter ? findActivityNode(root, nodeId, catalogByVersion) : null;
    const target = (node ? getChildSlots(node, catalogByVersion)[0]?.activities[0]?.nodeId : null) ?? nodeId;
    const path = root ? findNodeScopePath(root, target, activity => { const item = catalogByVersion.get(activity.activityVersionId); return item ? getActivityDisplay(item) : activity.nodeId; }, catalogByVersion) : null;
    if (!path) return;
    navigateToScope(path, target);
    showNode(target);
  };
  const showRanActivity = (execution: ActivityExecutionStateSummary) => {
    runSelection.queue(execution, runCanvas.graph!, runActivityLabel(runCanvas.graph!, catalog), findExecutableGraphNodeId(runCanvas.graph, execution)!);
    setRunValuesOpen(true);
    goToRanActivity(execution, false);
  };
  const isInDesign = (execution: ActivityExecutionStateSummary) => {
    const nodeId = findExecutableGraphNodeId(runCanvas.graph, execution);
    return Boolean(nodeId && findActivityNode(draft.state.rootActivity, nodeId, catalogByVersion));
  };
  const failedStep = runCanvas.graph ? observation.details?.incidents?.[0]?.activityExecutionId : undefined;
  /** Opens the step, or the reusable activity that it is a part of. */
  const showFailedStep = async (activityExecutionId: string) => {
    for (let id: string | null | undefined = activityExecutionId; id;) {
      const page = await browseActivityExecutions(context, testRun!.view.workflowExecutionId!, { anchorActivityExecutionId: id, limit: 1 });
      const execution: ActivityExecutionStateSummary | undefined = page.items[0]?.execution;
      if (execution && isInDesign(execution)) { showRanActivity(execution); return; }
      id = execution?.parentActivityExecutionId;
    }
  };
  // A panel that loads its data when it opens has to be mounted again when it is opened again.
  const whileOpen = (id: string, panel: React.ReactNode) => activeRightPanelId === id ? panel : null;
  const activityTabs = inspectedNode ? activityInspectorTabs({
    publishedHttpUrls: inspectedIsHttpEndpoint && !editorDoc.pinned && !documentAdapter && publicationStatus.status === "active"
      ? publicationStatus.slots.map(slot => <PublishedHttpEndpointUrl
          key={JSON.stringify([context.baseUrl, inspectedNode.nodeId, slot.slotName, slot.artifactId, slot.revision])}
          context={context}
          publication={slot}
          activityId={inspectedNode.nodeId}
          showChannel={publicationStatus.slots.length > 1 || slot.slotName !== "default"}
        />)
      : undefined,
    bpmnRoutingPanel: bpmnInspectorProps && selectedNode ? <BpmnElementConfiguration {...bpmnInspectorProps} showElementName={false} /> : undefined,
    bpmnDetailsPanel: bpmnInspectorProps && selectedNode ? <BpmnElementNameField element={bpmnInspectorProps.element} onChangeElement={bpmnInspectorProps.onChangeElement} readOnly={bpmnInspectorProps.readOnly} label="BPMN element name" /> : undefined,
    context,
    readOnly: editorDoc.readOnly,
    draftId: draft.id,
    expressionTooling: resolvedExpressionTooling,
    expressionEditorSessionScope,
    workflowState: draft.state,
    selectedNode: inspectedNode,
    selectedNodeLabel: inspectedLabel,
    selectedActivityType: inspectedDescriptor?.typeName ?? inspectedCatalogItem?.activityTypeKey ?? "Unknown",
    selectedPresentation: inspectedPresentation,
    selectedDescriptor: inspectedDescriptor,
    selectedReusableDefinitionId: inspectedReusableDefinitionId,
    selectedReusableSemanticVersion: inspectedCatalogItem?.activityDefinitionVersion,
    selectedReusableVersion: inspectedReusableVersion.data,
    selectedReusableVersionStatus: !inspectedReusableDefinitionId
        ? "idle"
        : inspectedReusableVersion.isPending
          ? "loading"
          : inspectedReusableVersion.isError
            ? "failed"
            : "ready",
    selectedRecommendedVersion: inspectedRecommendation,
    // The canvas already shows the only slot of its owner.
    selectedSlots: inspectedIsScopeOwner && inspectedSlots.length === 1 ? [] : inspectedSlots,
    catalog: availablePaletteCatalog,
    choicesForSlot,
    catalogByVersion,
    selectedSupportsScopedVariables: inspectedSupportsScopedVariables,
    propertyEditors,
    expressionEditors,
    expressionDescriptors,
    expressionDescriptorStatus,
    descriptorStatus,
    onRetryExpressionDescriptors: () => { void reloadExpressionDescriptors(); },
    scopedVariableAnalysis,
    activityDataSelection,
    focusInputKey: validationFocus?.nodeId === inspectedNode.nodeId ? validationFocus.inputKey : undefined,
    focusInputRequest: validationFocus?.nodeId === inspectedNode.nodeId ? validationFocus.request : undefined,
    onSelectedActivityChange: updateSelectedActivity,
    onSelectedStructureChange: updateSelectedStructure,
    onSelectedPresentationChange: updateSelectedPresentation,
    onChangeReusableVersion: openVersionChange,
    onEnterSlot: enterSlotScope,
    onReplaceSlotActivity: replaceSlotActivity,
  }).map(tab => ({ ...tab, content: <VariableScopeContext.Provider value={variableScopeFor(inspectedNode.nodeId)}>
    <VariableCreationContext.Provider value={variableCreation}>{tab.content}</VariableCreationContext.Provider>
  </VariableScopeContext.Provider> })) : [];
  // An element of a BPMN process without an activity, such as a gateway.
  const bpmnElement = selectedNode ? null : bpmnInspectorProps?.element;
  const placementNotice = selectedNode ? activityPaletteNotice(inspectedCatalogItem, paletteContext) : undefined;
  const testRunPanel = {
    id: "test-run",
    label: "Test run",
    content: <div className="wf-test-run-tab" ref={testRunTab} tabIndex={-1}>{testRun && testRunView === "result" ? <TestRunPanel testRun={testRun} context={context} observation={observation} currentDraftSignature={getDraftSignature(draft)} stimulusEditors={testStimulusEditors}
      publishedEquivalent={publishedEquivalent} onOpenRun={openWorkflowRun} activityLabels={activityLabels} onRunViewUpdated={editorDoc.updateTestRunView} onWaitDraftUpdated={editorDoc.updateTestRunWaitDraft}
      onShowFailedStep={failedStep ? () => { showFailedStep(failedStep).catch(cause => setError(describeWorkflowError(cause, "The failed step could not be opened."))); } : undefined}
      onNewRun={editorDoc.pinned ? undefined : () => switchTestRunView("setup")}
      executionControls={<AttachedTestRunControls expired={testRunExpired} canvas={{ ...runCanvas,
        attach: () => { if (!runCanvas.stale || editorDoc.showSnapshot()) runCanvas.attach(); } }} />}>
      {!testRunExpired && runCanvas.graph && testRun.view.workflowExecutionId ?
        <RanActivities context={context} workflowExecutionId={testRun.view.workflowExecutionId} graph={runCanvas.graph} isInDesign={isInDesign} catalog={catalog}
          refreshKey={observation.revision} active={activeRightPanelId === "test-run"}
          selectedId={runSelection.execution?.activityExecutionId} selectedNodeId={selectedNodeId} onSelect={showRanActivity}
          valuesOpen={runValuesOpen} onValuesOpenChange={setRunValuesOpen}
          renderValues={activity => <React.Suspense fallback={<p role="status">Loading values…</p>}>
            <RanActivityValues context={context} activity={activity} graph={runCanvas.graph!} catalog={catalog} expressionEditors={expressionEditors}
              prepared={runSelection.prepared?.observationRevision === observation.revision ? runSelection.prepared : undefined} refreshKey={observation.revision} />
          </React.Suspense>}>
          {inspectedNode && runCanvas.attached ? <DisclosureFold bodyClassName="wf-ran-activity-values" label={`Values of ${inspectedLabel}`} open={runValuesOpen} onOpenChange={setRunValuesOpen}>
            {runValuesOpen ? <React.Suspense fallback={<p role="status">Loading values…</p>}>
              <AttachedRunActivityInspector observationRevision={observation.revision} context={context} canvas={runCanvas} selection={runSelection}
                activityId={inspectedNode.nodeId} ownerId={scopeOwner?.nodeId ?? null} catalog={catalog} expressionEditors={expressionEditors} onEnter={execution => goToRanActivity(execution, true)} />
            </React.Suspense> : null}
          </DisclosureFold> : null}
        </RanActivities> : null}
    </TestRunPanel> : <>
      {testRun ? <StudioButton size="sm" variant="ghost" onClick={() => switchTestRunView("result")}><ArrowLeft size={14} aria-hidden="true" /> Back to the last result</StudioButton>
        : <PreviousTestRunNotice restoration={restoration} onOpenRun={openWorkflowRun} onShow={() => { switchTestRunView("result"); void restoration.restore(); }} />}
      {canvasView === "designer" ? whileOpen("test-run", <LazyWorkflowTestDrivePanel
        context={context}
        draft={draft}
        runInputEditors={runInputEditors}
        stimulusEditors={testStimulusEditors}
        setupState={testDriveSetup}
        onSetupStateChange={setTestDriveSetup}
        busy={busy}
        onStart={(...run) => {
          // The start button is disabled while the run starts and leaves with the setup.
          testRunTab.current?.focus();
          return runTestDrive(...run);
        }}
        onUpdateRun={updateTestDriveResult}
      />) : null}
    </>}</div>
  };
  const testRunPanels = documentAdapter || !mayManagePublications ? [] : [testRunPanel];
  const revealContribution = (nodeId: string) => {
    const canvasNodeId = navigateToActivity(nodeId);
    if (!canvasNodeId) return;
    setActiveInspectorTabId("inputs");
    showNode(canvasNodeId);
    queueCanvasNodeFocus(canvasNodeId);
  };
  const execution = inspectedNode ? executionTabs(inspectionAvailable,
    selectedNode ? activeInspectorTabId === "execution" : activeRightPanelId === "execution",
    { context, activity: inspectedNode, label: inspectedLabel, placementPath: selectedNode ? placement.path : undefined, names: draft.activityPresentation, reveal: revealContribution }) : [];
  const selectedTabs = [...activityTabs, ...execution];
  const inspector: StudioEditorTabbedPanel = selectedNode || bpmnElement ? {
    title: "Inspector",
    subject: bpmnElement ? bpmnElement.name?.trim() || bpmnElementTypeLabel(bpmnElement) : inspectedLabel,
    menu: [
      ...(selectedNode && isFlowchartScope && mayEdit ? [{ id: "start", label: "Set as start", icon: <Flag size={15} />, disabled: editorDoc.readOnly || selectedNode.nodeId === flowchartStartNodeId,
        title: selectedNode.nodeId === flowchartStartNodeId ? "The workflow already starts here" : undefined, onSelect: () => setStartNode(selectedNode.nodeId) }] : []),
      ...(selectedNode && inspectedIsHttpEndpoint ? [{ id: "http-request", label: "Send HTTP test request…", icon: <Send size={15} />, disabled: editorDoc.pinned || !publishedRuntimeExecutable?.artifactId,
        title: publishedRuntimeExecutable?.artifactId ? "Sends a real request to the published workflow" : "Publish this workflow before testing its HTTP endpoint", onSelect: () => setHttpTestRequestActivityId(selectedNode.nodeId) }] : []),
      { id: "copy-id", label: bpmnElement ? "Copy element ID" : "Copy node ID", icon: <Copy size={15} />,
        onSelect: () => { copyText(bpmnElement?.elementId ?? selectedNode!.nodeId).then(() => setStatus("ID copied."), () => setError("The ID could not be copied.")); } }
    ],
    notice: selectedNode && (inspectedNodeAvailability || placementNotice) ? <ActivityInspectorNotice availability={inspectedNodeAvailability} placement={placementNotice} /> : undefined,
    tabs: [
      ...(bpmnInspectorProps && bpmnElement ? [{ id: "settings", label: "Settings", content: <BpmnElementConfiguration key={bpmnElement.elementId} {...bpmnInspectorProps} /> }] : selectedTabs),
      // The run belongs to the workflow, but its values belong to the selected activity.
      ...(testRun || activeRightPanelId === "test-run" ? testRunPanels : [])
    ],
    activeTab: activeRightPanelId === "test-run" && !documentAdapter ? "test-run"
      : !bpmnElement && selectedTabs.some(tab => tab.id === activeInspectorTabId) ? activeInspectorTabId : bpmnElement ? "settings" : "inputs",
    onSelectTab: id => {
      if (id !== "test-run") setActiveInspectorTabId(id as ActivityInspectorTabId);
      setActiveRightPanelId(id === "test-run" ? id : "inspector");
    }
  } : {
    title: "Inspector",
    subject: documentAdapter ? "Template" : "Workflow",
    tabs: [
      { id: "inspector", label: inspectedLabel || "Activity", content: <>
        <p className="wf-muted">Select an activity to see its settings.</p>
        <ActivityInspectorSections tabs={activityTabs} />
      </> },
      ...execution,
      ...testRunPanels,
      ...availableDesignerPanels.sort((left, right) => (left.order ?? 500) - (right.order ?? 500)).map(({ id, title, component: ContributedPanel }) => ({
        id, label: title, content: panelContext && whileOpen(id, <ContributedPanel context={panelContext} />)
      }))
    ],
    activeTab: activeRightPanelId === "test-run" && !documentAdapter || execution.some(tab => tab.id === activeRightPanelId) || availableDesignerPanels.some(panel => panel.id === activeRightPanelId) ? activeRightPanelId : "inspector",
    onSelectTab: setActiveRightPanelId
  };

  // Promotion replaces the block and the workflow-owned references the planner rewrote (outputs reading block
  // results) in the same single history edit that native block commands use.
  const blockPromotion: BlockPromotionHost = {
    resourceKind: "workflow-definition",
    publicInputs: (draft.state.inputs ?? []).filter((input): input is WorkflowInput => Boolean(input) && typeof input === "object")
      .map(input => ({ referenceKey: input.referenceKey, name: input.name, type: input.type, isRequired: input.isRequired })),
    capabilities: promotionCapabilities.data ?? null,
    capabilitiesState: promotionCapabilities.isPending ? "loading" : promotionCapabilities.isError ? "failed" : "ready",
    expressionBoundary: promotionExpressionSupport,
    refreshCatalog,
    validate: async (document, referenceContext) => {
      if (!editorDoc.canEdit() || (!documentAdapter && !persistedDraft)) return { state: "unavailable", messages: ["Candidate validation is unavailable for this resource."] };
      const candidate = { ...draft, state: workflowPromotionState(draft.state, document, referenceContext), layout: document.layout, activityPresentation: document.activityPresentation };
      if (documentAdapter) return documentAdapter.validateCandidate?.(context, candidate) ?? { state: "unavailable", messages: ["This resource does not provide candidate validation."] };
      return validateWorkflowCandidate(context, persistedDraft!, candidate);
    },
    apply: async (document, referenceContext, selection, isCurrent) => {
      const next = { ...draft, state: workflowPromotionState(draft.state, document, referenceContext), layout: document.layout, activityPresentation: document.activityPresentation };
      if (!editorDoc.canEdit()) throw new Error("The resource is no longer editable.");
      const applied = await commitNativeBlock(draft, frames, selectedNodeId, next, selection, () => isCurrent() && editorDoc.canEdit());
      if (!applied) throw new Error("The source changed before the edit could be committed.");
      canvas.selectNodes(selection);
    },
    focusReplacement: queueCanvasNodeFocus
  };

  const errorCopying = {
    scope: notificationScope,
    onCopied: (label: string) => {
      setStatus(current => current === `Could not copy ${label}.` ? "" : current);
      notifySuccess(`${label} copied.`);
    },
    onCopyFailed: (label: string) => setStatus(`Could not copy ${label}.`)
  };
  const saveNow = () => { if (!busy) saveFromToolbar(); };
  const saveWhenEditing = editorDoc.readOnly ? undefined : saveNow;
  const pageSaveState: StudioEditorSaveState = metadataFailed
    ? { state: "failed", message: "The server did not accept the name and description.", onRetry: saveWhenEditing }
    : saveState.state === "failed" ? {
      state: "failed", message: saveState.error.message, onRetry: saveWhenEditing,
      detail: <WorkflowErrorDetail error={saveState.error} {...errorCopying} />
    }
    : saveState.state === "unsaved" ? { ...saveState, onSave: saveWhenEditing }
    : saveState;
  const pinnedReason = editorDoc.pinned ? "Go back to editing first." : undefined;
  const runLive = () => { void runPublishedWorkflow(); };
  const runLiveAction = !mayRunLive ? undefined : {
    label: "Run live version", icon: <Play size={14} aria-hidden="true" />, busyLabel: "Starting…", busy: !!publishedRun.runningArtifactId, disabledReason: canRunPublished ? undefined : runPublishedTitle, onAction: runLive
  };
  const publishing = operation === "publicationPreflight" || operation === "promoting" || operation === "publishing";
  const startingTestRun = operation === "testRunPreparing" || operation === "testRunStarting";
  const issues = [
    ...toEditorIssues(combinedValidationErrors, { activityLabels, onSelectNode: goToValidationNode, onSetAsStartNode: isFlowchartScope && !editorDoc.readOnly ? setStartNode : undefined }),
    ...(draftValidations.available === false || draftValidations.status === "error"
      ? [{ id: "unavailable", tone: "warning" as const, message: "The server can't check this workflow now. Some problems may only show when you publish." }] : [])
  ];
  const assistantActionTitle = aiProviderAvailable ? undefined : assistantUnavailableTitle;
  const menu: OverflowMenuItem[] = [
    ...(mayEdit ? [{ id: "autosave", label: "Autosave", selection: { type: "checkbox", checked: autosaveEnabled }, onSelect: () => setAutosaveEnabled(!autosaveEnabled) } satisfies OverflowMenuItem] : []),
    ...(!mayEdit ? [] : documentAdapter ? [{ id: "copy", label: "Save a copy…", icon: <Boxes size={15} />, onSelect: () => setSaveTemplateOpen(true) }]
      : templatesAvailable ? [{ id: "template", label: "Save as template…", icon: <Boxes size={15} />, disabled: busy, onSelect: () => setSaveTemplateOpen(true) }] : []),
    ...(!documentAdapter && findRisksAction ? [{ id: "risks", group: "Assistant", label: "Review risks", icon: <Sparkles size={15} />, disabled: busy || !aiProviderAvailable, title: assistantActionTitle,
      onSelect: () => dispatchAiAction(ai, findRisksAction, { definition: details.definition, draft }) }] : []),
    ...(!documentAdapter && mayEdit && proposeUpdateAction ? [{ id: "propose", group: "Assistant", label: "Propose an update", icon: <Sparkles size={15} />, disabled: busy || !aiProviderAvailable, title: assistantActionTitle,
      onSelect: () => dispatchAiAction(ai, proposeUpdateAction, { definition: details.definition, draft }) }] : []),
    { id: "export", group: "Import and export", label: "Export JSON", icon: <Download size={15} />, onSelect: exportJson },
    ...(!documentAdapter && executableArtifactExport.supported && may(workflowPermissions.readPublishing) ? [{ id: "artifact", group: "Import and export", label: "Export artifact", icon: <PackageOpen size={15} />, disabled: busy || !publishedExecutable,
      title: publishedExecutable ? "Download the compiled workflow for a runtime engine" : "Publish this workflow first. Only a published version is compiled.",
      onSelect: () => { void exportExecutableArtifact(); } }] : []),
    ...(!documentAdapter && canUseBpmnInterchange ? [
      ...(mayEdit ? [{ id: "import-bpmn", group: "Import and export", label: "Import BPMN…", icon: <Upload size={15} />, disabled: busy, title: "Replaces this process", onSelect: () => bpmnFileInputRef.current?.click() }] : []),
      { id: "export-bpmn", group: "Import and export", label: "Export BPMN", icon: <Download size={15} />, onSelect: () => { void exportBpmn(); } }
    ] : []),
    ...publicationActions
  ];
  const dataViews = ([["variables", "Variables"], ["inputs", "Inputs"], ["outputs", "Outputs"]] as const).map(([id, label]) => ({
    id, label, count: draft.state[id]?.length ?? 0, content: <VariableScopeContext.Provider value={variableScopeFor(workflowVariableScopeId)}>
      <WorkflowDataView section={id} state={draft.state} options={declarationOptions} readOnly={editorDoc.readOnly} onStateChange={updateDraftState} />
    </VariableScopeContext.Provider>
  }));
  const designer = <StudioEditorWorkspace ref={workspaceRef} storageId="workflow" canvasLabel="Workflow designer canvas" palette={mayEdit ? palette : undefined}
    inspector={inspector}>
    <div className="wf-canvas-shell">
          {frames.length ? <ScopeBreadcrumb frames={visibleFrames} onNavigate={next => navigateToScope(next, null)} /> : null}
          {mayEdit && draft.state.rootActivity ? <NativeBlockCommands
            endpoint={context}
            bpmnImportFile={frames.length === 0 ? bpmnImportFile : null}
            onBpmnImportFileConsumed={() => setBpmnImportFile(null)}
            context={{
              document: { rootActivity: draft.state.rootActivity, layout: draft.layout, activityPresentation: draft.activityPresentation ?? [], workflowVariables: draft.state.variables ?? [] },
              catalog, scope: frames, canEdit: editorDoc.canEdit() && canAddActivitiesToCanvas && !isUnsupportedDesigner,
              referenceContext: [Object.fromEntries(Object.entries(draft.state).filter(([key]) => key !== "rootActivity"))],
              sourceKey: JSON.stringify([draft, persistedDraft, selectedCanvasNodeIds, documentAdapter?.assistantResource?.revision(), descriptorStatus]),
              expressionScopePreservation: composeExpressionScopePreservation(expressionEditors)
            }}
            selectedNodeIds={selectedCanvasNodeIds}
            createPosition={nextNativeBlockPosition(authoringNodes, selectedNodeId)}
            validate={async document => {
              if (!editorDoc.canEdit() || (!documentAdapter && !persistedDraft)) return { state: "unavailable", messages: ["Candidate validation is unavailable for this resource."] };
              const candidate = { ...draft, state: nativeBlockWorkflowState(draft.state, document), layout: document.layout, activityPresentation: document.activityPresentation };
              if (documentAdapter) return documentAdapter.validateCandidate?.(context, candidate) ?? { state: "unavailable", messages: ["This resource does not provide candidate validation."] };
              return validateWorkflowCandidate(context, persistedDraft!, candidate);
            }}
            apply={async (document, selection, isCurrent) => {
              const next = { ...draft, state: nativeBlockWorkflowState(draft.state, document), layout: document.layout, activityPresentation: document.activityPresentation };
              if (!editorDoc.canEdit()) throw new Error("The resource is no longer editable.");
              const applied = await commitNativeBlock(draft, frames, selectedNodeId, next, selection, () => isCurrent() && editorDoc.canEdit());
              if (!applied) throw new Error("The source changed before the edit could be committed.");
              canvas.selectNodes(selection);
              if (selection[0]) queueCanvasNodeFocus(selection[0]);
            }}
            promotion={blockPromotion}
            open={nodeId => {
              const node = scope?.slot.activities.find(item => item.nodeId === nodeId);
              const slot = node && getChildSlots(node, catalogByVersion).find(item => item.property === "activities");
              if (node && slot) enterSlotScope(nodeId, slot, slotCrumbLabel(resolveActivityLabel(presentationByNodeId.get(nodeId), catalogByVersion.get(node.activityVersionId), nodeId), slot));
            }}
          /> : null}
          {isCompensationScopeCanvas && scopeOwner && !isUnsupportedDesigner ? (
            <CompensationScopeDesigner
              owner={scopeOwner}
              nodes={nodes}
              selectedNodeId={selectedNodeId}
              readOnly={!canAddActivitiesToCanvas}
              canvasRef={canvasRef}
              onSelect={selectEditorNode}
              onChangeSteps={(edit, nextStatus) => {
                // An open picker targets a row by index; once rows change, that index may name another step.
                setCompensationPick(null);
                updateCompensationSteps(edit, nextStatus);
              }}
              onRequestActivity={(target, anchor) => setCompensationPick({ target, ...anchor })}
              onOpenSlot={(ownerId, label, slot) => enterSlotScope(ownerId, slot, slotCrumbLabel(label, slot))}
            >
              {compensationPick ? (
                <ConnectMenu
                  clientX={compensationPick.clientX}
                  clientY={compensationPick.clientY}
                  activities={offered} placement={placement}
                  onPick={pickCompensationActivity}
                  onClose={() => setCompensationPick(null)}
                />
              ) : null}
            </CompensationScopeDesigner>
          ) : scope?.slot.mode === "sequence" && scope.slot.cardinality === "many" && !isUnsupportedDesigner ? (
            <SequenceDesigner
              nodes={nodes.filter(node => node.type !== "bpmnElement")}
              selectedNodeId={selectedNodeId}
              readOnly={!canAddActivitiesToCanvas}
              canvasRef={canvasRef}
              availabilityLookup={availabilityLookup}
              onSelect={selectEditorNode}
              onSelectMany={selectEditorNodes}
              onInsert={openSequenceInsertMenu}
              onDropActivity={(versionId, index) => {
                const activity = paletteCatalog.find(item => item.activityVersionId === versionId);
                if (activity) insertSequenceActivity(activity, index);
              }}
              onMove={moveSequenceActivity}
              onDelete={deleteCanvasNodes}
              onContextMenu={canAddActivitiesToCanvas ? openCanvasMenu : undefined}
              onDuplicate={nodeId => duplicateSelectedActivities([nodeId])}
              onSetWorkflowStart={setWorkflowStart}
              onAddCollectionItem={addCollectionSlotItem}
              onOpenSlot={(ownerId, label, slot) => enterSlotScope(ownerId, slot, slotCrumbLabel(label, slot))}
            >
              {connectMenu ? <ConnectMenu clientX={connectMenu.clientX} clientY={connectMenu.clientY} activities={offered} placement={placement} onPick={onConnectMenuPick} onClose={() => setConnectMenu(null)} /> : null}
            </SequenceDesigner>
          ) : <GraphAuthoringCanvas
            canvasRef={canvasRef}
            nodeActions={nodeActions}
            nodeResize={isFlowchartDesigner && !editorDoc.readOnly ? resizeNode : null}
            collectionAction={canAddActivitiesToCanvas ? addCollectionSlotItem : null}
            canvasProps={{
              tabIndex: -1,
              "aria-label": "Workflow canvas",
              onDragOver: onCanvasDragOver,
              onDragLeave: onCanvasDragLeave,
              onDrop: onCanvasDrop,
              // The Menu key, while the canvas itself has the focus.
              onContextMenu: nodeActions ? event => { if (event.target === event.currentTarget) openCanvasMenu(event, null); } : undefined,
              onKeyDownCapture: event => activateWorkflowCanvasNode(event, selectEditorNode)
            }}
            edgeActions={editorDoc.readOnly ? null : edgeActions}
            availabilityLookup={availabilityLookup}
            slotNavigation={slotNavigation}
            reactFlowProps={{
              nodes,
              edges: authoringEdges,
              onInit: setReactFlowInstance,
              onMoveEnd,
              onNodesChange,
              onEdgesChange,
              onNodesDelete,
              onEdgesDelete,
              onConnect,
              onConnectStart: canCreateActivityFromPort ? onConnectStart : undefined,
              onConnectEnd: canCreateActivityFromPort ? onConnectEnd : undefined,
              onReconnect: isFlowchartDesigner || isBpmnDesigner ? onReconnect : undefined,
              isValidConnection,
              onDragOver: onCanvasDragOver,
              onDragLeave: onCanvasDragLeave,
              onDrop: onCanvasDrop,
              onPaneClick: () => select(null),
              onPaneContextMenu: nodeActions ? event => openCanvasMenu(event, null) : undefined,
              onNodeClick: (_, node) => {
                if (runCanvas.attached) selectEditorNode(node.id);
                else {
                  canvas.inspectSelectedNode(node.id);
                  revealEditorInspector();
                }
              },
              onNodeContextMenu: nodeActions ? (event, node) => openCanvasMenu(event, node.id) : undefined,
              onSelectionContextMenu: nodeActions ? (event, selected) => openCanvasMenu(event, selected[0].id) : undefined,
              onEdgeContextMenu: nodeActions && isFlowchartDesigner ? (event, edge) => {
                event.preventDefault();
                setCanvasMenu({ kind: "connection", edgeId: edge.id, x: event.clientX, y: event.clientY });
              } : undefined,
              onNodeDragStop: isUnsupportedDesigner || editorDoc.readOnly ? undefined : commitLayout,
              nodesConnectable: canCreateActivityFromPort,
              nodesDraggable: !isUnsupportedDesigner && !editorDoc.readOnly,
              // The key is heard on the whole page, and this canvas stays mounted behind the other tabs.
              deleteKeyCode: canvasView !== "designer" || isUnsupportedDesigner || editorDoc.readOnly ? null : ["Backspace", "Delete"]
            }}
            onAutoLayout={canAutoLayout && !editorDoc.readOnly ? autoLayout : undefined}
            overlays={<>
            {editorDoc.readOnly ? null : insideEmptySlot ? (
              <SlotEmptyState
                slotLabel={scope?.slot.label ?? "this slot"}
                catalog={paletteCatalog}
                onPickActivity={pickActivityForEmptySlot}
                onBrowseAll={openEmptyConnectMenu}
              />
            ) : (isFlowchartDesigner || isBpmnDesigner) && nodes.length === 0 ? (
              <button type="button" className="wf-empty-canvas-add" onClick={() => openEmptyConnectMenu()}>
                <Plus size={15} /> Add activity
              </button>
            ) : null}
            {connectMenu ? (
              <ConnectMenu
                clientX={connectMenu.clientX}
                clientY={connectMenu.clientY}
                activities={offered} placement={placement}
                elements={connectMenu.kind === "fromEmpty" ? elements : emptyGraphElements}
                onPick={onConnectMenuPick}
                onPickElement={onConnectMenuPickElement}
                onClose={() => setConnectMenu(null)}
              />
            ) : null}
            </>}
          />}
          {canvasMenu ? <CanvasContextMenu
            key={canvasMenu.kind}
            target={canvasMenu}
            selectedCount={selectedCanvasNodeIds.length}
            addActivity={(canvasMenu.kind === "canvas" ? canDuplicateActivities || !scope : canCreateActivityFromPort && (scope?.slot.mode === "sequence" || nextPorts.length)) ? addActivityFromCanvasMenu : undefined}
            addAfter={(nodeId, portName) => nodeActions?.addAfter(nodeId, portName, { clientX: canvasMenu.x, clientY: canvasMenu.y })}
            setAsStart={isFlowchartScope && canvasMenu.kind === "activities" && canvasMenu.nodeId !== flowchartStartNodeId ? () => setStartNode(canvasMenu.nodeId) : undefined}
            workflowStart={menuNode?.data.workflowStartEnabled === undefined ? undefined
              : { enabled: menuNode.data.workflowStartEnabled, toggle: () => setWorkflowStart(menuNode.id, !menuNode.data.workflowStartEnabled) }}
            move={menuNode && scope?.slot.mode === "sequence" ? {
              up: menuNodeIndex > 0 ? () => moveSequenceActivity(menuNode.id, menuNodeIndex - 1) : undefined,
              down: menuNodeIndex < nodes.length - 1 ? () => moveSequenceActivity(menuNode.id, menuNodeIndex + 2) : undefined
            } : undefined}
            copy={copySelectedActivities}
            canPaste={hasCopiedActivities()}
            paste={() => pasteCopiedActivities(canvasMenu.kind === "activities" ? { insertAfterNodeId: canvasMenu.nodeId } : { at: canvas.toCanvasPosition(canvasMenu.x, canvasMenu.y) ?? undefined })}
            duplicate={canDuplicateActivities ? duplicateSelectedActivities : undefined}
            deleteActivities={() => deleteCanvasNodes(selectedCanvasNodeIds)}
            insertActivity={edgeId => edgeActions.requestInsertActivity(edgeId, canvasMenu.x, canvasMenu.y)}
            deleteConnection={edgeActions.deleteEdge}
            onClose={() => setCanvasMenu(null)}
          /> : null}
    </div>
  </StudioEditorWorkspace>;

  return (
    <InputDraftsProvider value={inputDrafts}>
    <div ref={editorRootRef} className="wf-editor" data-studio-workflow-editor="" data-studio-workspace-backdrop="none">
      <StudioEditorPage
        ref={pageRef}
        title={details.definition.name}
        subject={subject}
        breadcrumbs={breadcrumbs}
        status={<WorkflowDraftStatus template={!!documentAdapter} draftIsLive={draftIsLive} mayEdit={mayEdit} />}
        live={documentAdapter ? undefined : livePublicationLine(publicationStatus)}
        save={mayEdit ? pageSaveState : undefined}
        history={!mayEdit ? undefined : { canUndo: canUndoNow && !editorDoc.readOnly, canRedo: canRedoNow && !editorDoc.readOnly, onUndo: undo, onRedo: redo }}
        secondaryAction={documentAdapter ? undefined : !mayManagePublications ? runLiveAction : {
          label: "Test run",
          icon: <Play size={14} aria-hidden="true" />,
          busyLabel: "Starting…",
          busy: startingTestRun,
          disabledReason: operations?.testRuns.state === "unavailable" ? operations.testRuns.reason ?? "Test runs are unavailable on this server."
            : pinnedReason ?? (!draft.state.rootActivity ? "Add an activity first." : busy ? "Wait until the current action is done." : undefined),
          onAction: run,
          options: mayRunLive ? [{ id: "live", label: "Run live version", detail: canRunPublished ? details.definition.publishedVersion ?? undefined : undefined, disabled: !canRunPublished, title: runPublishedTitle, onSelect: runLive }] : []
        }}
        primaryAction={documentAdapter || !mayPublish ? undefined : {
          label: "Publish",
          busyLabel: "Publishing…",
          busy: publishing,
          disabledReason: publicationUnavailableReason ?? pinnedReason ?? (busy ? "Wait until the current action is done." : undefined),
          onAction: () => { void preparePublication("publish"); },
          options: [{ id: "review", label: "Review & publish", disabled: Boolean(publicationUnavailableReason) || busy, onSelect: () => { void preparePublication("review"); } }]
        }}
        menu={menu}
        notice={<>
      {error ? (
        <WorkflowAlert
          error={error}
          onDismiss={() => setError("")}
          {...errorCopying}
        />
      ) : null}
      {editorDoc.pinned ? <StudioAlert>
        This is the workflow as it was tested. You can't change it here, and your own changes are kept. <StudioButton size="sm" onClick={returnToEditing}>Return to editing</StudioButton>
      </StudioAlert> : null}
      {isBpmnDesigner ? <BpmnNotRunnableNotice resource="workflow" /> : null}
        </>}
        issues={editorDoc.pinned ? undefined : issues}
        checking={localDraftValidation.pending || draftValidations.status === "loading"
          || (!documentAdapter && draftValidations.available !== false && draftValidations.status === "idle"
            && (saveState.state === "unsaved" || saveState.state === "failed" ? "Save to check for issues" : true))}
        activeView={canvasView}
        onSelectView={view => setCanvasView(view as CanvasView)}
        views={[
          { id: "designer", label: "Designer", content: designer },
          { id: "properties", label: "Properties", content: (
            <WorkflowPropertiesView
              details={details}
              draft={draft}
              context={context}
              organization={!documentAdapter &&
                <WorkflowOrganizationFields context={context} definitionId={details.definition.id} name={details.definition.name} onSaved={() => notifySuccess("Workflow organization updated")} />}
              readOnly={editorDoc.readOnly}
              onStateChange={updateDraftState}
              onDefinitionMetaChange={updateDefinitionMeta}
            />
          ) },
          ...dataViews,
          { id: "versions", label: "Versions", content: (
            <div className="wf-versions-view">
              <WorkflowVersionHistory
                definitionId={details.definition.id}
                versions={details.versions ?? []}
                latestVersionId={details.definition.latestVersionId}
                publishedVersionIds={publicationStatus.status === "active" ? publicationStatus.slots.map(slot => slot.versionId) : []}
                workingDraft={Boolean(details.draft) && !editorDoc.readOnly}
                workingDraftSourceVersion={details.definition.draftSourceVersion}
                catalog={catalog}
                loadVersion={versionId => getWorkflowDefinitionVersion(context, versionId)}
                actions={editorDoc.pinned ? undefined : versionActions.actions}
                assistant={documentAdapter ? undefined : versionAssistant}
              />
            </div>
          ) },
          { id: "code", label: "Code", content: (
            <WorkflowCodeView draft={editableDraft ?? draft} readOnly={editorDoc.readOnly} inspectionSnapshot={editorDoc.pinned ? draft : undefined} onApply={applyEditedJson} />
          ) }
        ]}
      />
      {/* Below the page: the notice arrives after a rename commits, and above it would move the tabs under a click. */}
      <VariableRenameNotice
        outcome={variableRename.outcome}
        labelFor={variableRenameLabel}
        onSelectReference={goToRenamedReference}
        onDismiss={dismissVariableRename}
      />
      <WorkflowActionMessage message={status} onExpired={clearStatus} />
      {canUseBpmnInterchange ? (
        <input
          ref={bpmnFileInputRef}
          type="file"
          accept=".bpmn,.xml"
          style={{ display: "none" }}
          aria-label="Import BPMN file"
          onChange={event => {
            const file = event.target.files?.[0];
            event.target.value = "";
            if (file) setBpmnImportFile(file);
          }}
        />
      ) : null}

      {saveTemplateOpen ? <LazyDialog label="template dialog"><SaveWorkflowTemplateDialog context={context} draft={draft} name={details.definition.name + (documentAdapter ? " copy" : "")} description={details.definition.description} onClose={() => setSaveTemplateOpen(false)} /></LazyDialog> : null}
      {!documentAdapter && publishedRun.pending ? <WorkflowRunInputDialog
        inputs={publishedRun.pending.inputs}
        requiresCorrelationId={publishedRun.pending.requiresCorrelationId}
        editors={runInputEditors}
        busy={!!publishedRun.runningArtifactId}
        returnFocusTo={publishedRun.pending.opener}
        onSubmit={(inputs, correlationId) => { void publishedRun.confirm(inputs, correlationId); }}
        onCancel={publishedRun.cancel}
      /> : null}

      {versionChange ? (
        <LazyDialog label="exact version review">
          <ActivityVersionChangeDialog
            context={context}
            draft={draft}
            occurrence={versionChange.occurrence}
            current={versionChange.current}
            recommendation={versionChange.recommendation}
            onApply={applyVersionChange}
            onCancel={cancelVersionChange}
          />
        </LazyDialog>
      ) : null}

      {versionActions.dialog}
      {publicationReview ? (
        <PublicationReviewDialog
          review={publicationReview}
          busy={busy}
          onReview={reviewPublication}
          onPublish={confirmPublication}
          onCancel={cancelPublication}
          onOpenPublishedExecutable={openPublishedExecutable}
          canOpenValidationIssue={message => !!locatablePublicationValidation(message)}
          onOpenValidationIssue={openValidationIssueFromReview}
        />
      ) : null}

      {httpTestRequestActivityId ? (
        <LazyDialog label="HTTP request tool">
          <HttpTestRequestDialog
            context={context}
            open
            artifactId={publishedRuntimeExecutable?.artifactId ?? null}
            authoredActivityId={httpTestRequestActivityId}
            onClose={() => setHttpTestRequestActivityId(null)}
            publicationUnavailableReason={publicationUnavailableReason}
            onPublishDraft={mayPublish ? () => {
              setHttpTestRequestActivityId(null);
              if (unsavedInputErrors.length > 0) pageRef.current?.showIssues();
              else void preparePublication("review");
            } : undefined}
            onOpenPublishedVersion={() => {
              setHttpTestRequestActivityId(null);
              openPublishedExecutable();
            }}
          />
        </LazyDialog>
      ) : null}

      {expressionValidationWarning ? (
        <StudioDialog open role="alertdialog" title="Expression validation is unavailable" onClose={cancelUnavailableExpressionValidation}
          dismissOnOutsideClick={false}
          description="The backend cannot currently verify every expression. No known blocking error was found, but this Test Run may fail. Proceed only if you accept that risk."
          footer={<StudioDialogFooter onCancel={cancelUnavailableExpressionValidation} confirmLabel="Proceed with Test Run"
            confirmType="button" onConfirm={() => { void confirmUnavailableExpressionValidation(); }} />} />
      ) : null}

    </div>
    </InputDraftsProvider>
  );
}
