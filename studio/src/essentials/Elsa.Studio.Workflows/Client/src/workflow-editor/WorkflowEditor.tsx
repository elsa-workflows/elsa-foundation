import type { StudioExpressionEditorEdit } from "@elsa-workflows/studio-sdk";
import { captureCanvasFocusIntent, type CanvasFocusIntent } from "../graph-authoring/useGraphCanvasInteractions";

import { readWorkflowInputs } from "../workflowReferenceAuthoring";
import { useWorkflowNativeBlockCommit } from "./useWorkflowNativeBlockCommit";
import type { GraphAuthoringView } from "../graph-authoring/GraphAuthoringView";
import { presentationScopeFrames } from "../graph-authoring/presentationScopeFrames";
import { NativeBlockCommands } from "../graph-authoring/NativeBlockCommands";
import { nativeBlockWorkflowState } from "../graph-authoring/nativeBlockEditorContext";
import { nextNativeBlockPosition } from "../graph-authoring/nativeBlockPlacement";
import { composeExpressionScopePreservation } from "../graph-authoring/expressionScopePreservation";
import { composePromotionExpressionSupport } from "../graph-authoring/promotionExpressionSupport";
import type { BlockPromotionHost } from "../graph-authoring/BlockPromotionDialog";
import { workflowPromotionState } from "../graph-authoring/blockPromotionHostDocuments";
import { validateWorkflowCandidate } from "../api/nativeBlockValidation";
import { getWorkflowDefinitionVersion } from "../api/workflowDesign";
import { evaluateBackendRequirements, studioBackendCapabilitiesChangedEvent, type StudioBackendSession, qualifyStudioBackendPath } from "@elsa-workflows/studio-sdk";
import { StudioDialog, StudioDialogFooter, StudioTabs, type StudioTabItem } from "@elsa-workflows/studio-ui";
import type { WorkflowEditorDocumentAdapter } from "./WorkflowEditorDocumentAdapter";
import { activityPaletteNotice, getActivityPaletteContext, isActivityOfferedInContext } from "../graph-authoring/activityPaletteContext";
import React, { useCallback, useEffect, useId, useMemo, useRef, useState } from "react";
import { Boxes, Code2, Download, History, LogIn, LogOut, ListTree, Variable, Package, PackageOpen, Play, Plus, SlidersHorizontal, Sparkles, Upload, Workflow as WorkflowIcon } from "lucide-react";
import { authSessionEndedEvent, authSessionStartedEvent, expressionEditorSessionEndedEvent, useStudioThemeLayout, useStudioWorkspaceTitle, type StudioActivityPropertyEditorContribution, type StudioWeaverRegistry, type StudioEndpointContext, type StudioExpressionEditorContribution, type StudioExpressionToolingClient, type StudioWorkflowDesignerPanelContribution, type StudioWorkflowRunInputEditorContribution, type StudioTestStimulusEditorContribution, type StudioWorkflowRunRelatedLinkContribution } from "@elsa-workflows/studio-sdk";
import type { ActivityCatalogItem, ActivityNode, ValidationError, WorkflowDraft, WorkflowInput } from "../workflowTypes";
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
} from "../workflowAdapter";
import { VariableRenameContext } from "../variableRenameContext";
import { workflowVariableScopeId } from "../variableRename";
import { VariableRenameNotice, useVariableRename } from "./VariableRenameNotice";
import {
  indexActivityPresentation,
  resolveActivityLabel,
  updateActivityPresentation
} from "../activityPresentation";
import { buildDraftFromJson } from "../workflowSerialization";
import { WorkflowVersionHistory } from "./WorkflowVersionHistory";
import { WorkflowCodeView } from "../WorkflowCodeView";
import { withWorkflowStartEnabled } from "../workflowStartEditing";
import { getWorkflowStartEnabled } from "../workflowStart";
import { WorkflowDataView, WorkflowPropertiesView } from "../WorkflowPropertiesView";
import { loadActivityIconRegistry } from "../activityIconView";
import { weaverUnavailableTitle } from "./constants";

const AttachedRunActivityInspector = React.lazy(async () => ({ default: (await import("./AttachedRunActivityInspector")).AttachedRunActivityInspector }));
const WorkflowOrganizationButton = React.lazy(async () => ({ default: (await import("./WorkflowOrganizationButton")).WorkflowOrganizationButton }));

void loadActivityIconRegistry().catch(() => undefined);
import type { CanvasView, WorkflowDesignerPanelContext, WorkflowEditorError, WorkflowEditorOperation, WorkflowEditorPanelTab, WorkflowErrorInput, WorkflowTestDriveSetupState } from "./editorTypes";
import type { WorkflowNodeActions, WorkflowSlotNavigation } from "./contexts";
import {
  createNodeId,
  dispatchAiAction,
  describeWorkflowError,
  findAiAction,
  getDraftSignature,
  groupActivityPalette,
  normalizeWorkflowError,
  formatExecutableRunError
} from "./editorHelpers";
import {
  hasNonCollapsedTextSelection,
  isActivityClipboardShortcutBlocked,
  isWorkflowEditorKeyboardTarget
} from "./activityClipboardShortcuts";
import { ActivityCanvasContextMenu } from "./ActivityCanvasContextMenu";
import { matchActivityClipboardShortcut } from "./duplicateActivities";
import { useActivityClipboard } from "./useActivityClipboard";
import { WorkflowAlert } from "./WorkflowAlert";
import { WorkflowEditorToolbar } from "./WorkflowEditorToolbar";
import { ConnectMenu } from "./graph";
import { PanelTabList, compareWorkflowPanelTabs } from "./PanelTabList";
import { ScopeBreadcrumb } from "./ScopeBreadcrumb";
import { ValidationPanel, WorkflowRuntimePanel } from "./editorPanels";
import { AttachedTestRunControls } from "./AttachedTestRunControls";
import { useTestRunObservation } from "./useTestRunObservation";
import { useTestRunRestoration } from "./useTestRunRestoration";
import { useTestRunExpired } from "./useHasExpired";
import { usePinnedEditorDocument } from "./usePinnedEditorDocument";
import { useEditorRunCanvas } from "./useEditorRunCanvas";
import { useAttachedExecutionSelection } from "./useAttachedExecutionSelection";
import { activateWorkflowCanvasNode } from "./workflowAccessibility";
import { useDraftValidations } from "./useDraftValidations";
import { useExecutableArtifactExport } from "./useExecutableArtifactExport";
import { combineValidationErrors, detectStructuralValidationErrors } from "../draftValidation";
import { useContributionDraftValidation } from "../useContributionDraftValidation";
import {
  collectContributionDraftValidation,
  contributionDraftValidationCollectors
} from "../contributionDraftValidation";
import { createValidationActivityLabels, humanizeValidationErrors } from "../validationActivityLabels";
import { parseValidationErrorPath } from "../validationDiagnostics";
import { WorkflowArtifactsPanel } from "./WorkflowExecutables";
import { WorkflowRunInputDialog } from "./WorkflowRunInputDialog";
import { describeExecutableRunError } from "./executableRunHelpers";
import { notifyPublishedRunOutcome, notifyUnknownRunOutcome, resolvePublishedDefinitionRunTarget, useExecutableWorkflowRun } from "./useExecutableWorkflowRun";
import { LazyWorkflowTestDrivePanel } from "./lazyTestDriveUi";
import { useSidePanelLayout } from "./useSidePanelLayout";
import { useDraftHistory } from "./useDraftHistory";
import { editorCommandHistory, forgetRemovedNodes, useWorkflowDocument, type WorkflowDraftRecipe } from "./workflowDocument";
import { useWorkflowCanvas } from "./useWorkflowCanvas";
import { useWorkflowGraphOperationBatch } from "./useWorkflowGraphOperationBatch";
import { useWorkflowPersistence } from "./useWorkflowPersistence";
import { useWorkflowActivityDataSelection } from "./useWorkflowActivityDataSelection";
import { resolveWorkflowActivityCanvasTarget } from "./workflowActivityCanvasTarget";
import { useWorkflowEditorData } from "./useWorkflowEditorData";
import { useDefinitionMetadata } from "./useDefinitionMetadata";
import { DirectBpmnPublishAction } from "./DirectBpmnPublishAction";
import { useWorkflowOperations } from "./useWorkflowOperations";
import { useDraftEquivalence } from "./useDraftEquivalence";
import { useWorkflowScope } from "./useWorkflowScope";
import { useWorkflowContextBridge } from "./useWorkflowContextBridge";
import { ActivityPalettePanel } from "./ActivityPalettePanel";
import { SequenceDesigner } from "../graph-authoring/SequenceDesigner";
import { addCollectionItem, getCollectionSlots, type CollectionSlot } from "../collectionSlots";
import { CompensationScopeDesigner, type CompensationActivityTarget } from "../graph-authoring/CompensationScopeDesigner";
import {
  addCompensationStep,
  compensationStepsSlotId,
  compensationValidationTarget,
  readCompensationSteps,
  updateCompensationStep,
  withCompensationSteps,
  type CompensationStep
} from "../compensationScope";
import { GraphAuthoringCanvas } from "../graph-authoring/GraphAuthoringCanvas";
import { GraphAuthoringWorkbench } from "../graph-authoring/GraphAuthoringWorkbench";
import { AddStepButton, authorsInline } from "../graph-authoring/AddStepButton";
import { filterGraphAuthoringContributions } from "../graph-authoring/graphAuthoringContributions";
import {
  InspectorPanel,
  resolveActivityInspectorTabId,
  type ActivityInspectorTabId
} from "./InspectorPanel";
import { BpmnElementInspector, BpmnElementConfiguration, BpmnElementNameField } from "../bpmn/BpmnElementInspector";
import { bpmnPaletteElements, directHumanBpmnElement } from "../bpmn/bpmnPaletteElements";
import { emptyGraphElements } from "../graph-authoring/graphPaletteElements";
import { bpmnGatewayConversionBlocker, bindBpmnDecision, collectOwnedNodeIds, findBpmnElement, readBpmnElements, readBpmnSequenceFlows, updateBpmnDefaultFlow, updateBpmnElement, updateBpmnFlow } from "../bpmn/bpmnAdapter";
import { bpmnElementTypeLabel, isBpmnDecisionType, bpmnStructureKind, type BpmnElement, type BpmnSequenceFlow } from "../bpmn/bpmnTypes";
import { notifySuccess, useNotificationGuard } from "./notifications";
import { exportBpmnDocument, withDiagramFromLayout } from "../api/bpmnInterchange";
import { SlotEmptyState } from "./SlotEmptyState";
import { PublicationReviewDialog } from "./PublicationReviewDialog";
import { useAiProviderAvailability } from "./useAiProviderAvailability";
import { useActivityAuthoringCapabilities, useFullActivityDefinitionVersion } from "../api/activityDesign";
import { isHttpEndpointType } from "./httpTestRequest";
import { useWorkflowEditorSaveCommands } from "./useWorkflowEditorSaveCommands";
import { createLazyExpressionToolingClient } from "../expression-tooling/lazyExpressionToolingClient";
import type { ExpressionToolingCacheIdentity } from "../expression-tooling/expressionToolingClient";
import type { ActivityClipboardScope } from "./activityClipboardOrigin";

const SaveWorkflowTemplateDialog = React.lazy(() => import("./SaveWorkflowTemplateDialog").then(module => ({ default: module.SaveWorkflowTemplateDialog })));

const ActivityVersionChangeDialog = React.lazy(() =>
  import("./ActivityVersionChangeDialog").then(module => ({ default: module.ActivityVersionChangeDialog })));
const HttpTestRequestDialog = React.lazy(() =>
  import("./HttpTestRequestDialog").then(module => ({ default: module.HttpTestRequestDialog })));

export { PublicationReviewDialog } from "./PublicationReviewDialog";

import type { WorkflowWeaverController } from "../workflowWeaver";

export function WorkflowEditor({
  context,
  backendSession,
  onOpenBpmnProcesses,
  definitionId,
  requestedPanel,
  documentAdapter,
  ai,
  weaver,
  propertyEditors,
  expressionEditors,
  runRelatedLinks = [],
  expressionTooling,
  expressionToolingIdentity,
  clipboardScope = expressionToolingIdentity,
  runInputEditors,
  testStimulusEditors,
  workflowDesignerPanels,
  autosaveEnabledByDefault,
  operations,
  onBack
}: {
  context: StudioEndpointContext;
  backendSession?: StudioBackendSession;
  onOpenBpmnProcesses?(): void;
  definitionId: string;
  requestedPanel?: "artifacts" | null;
  documentAdapter?: WorkflowEditorDocumentAdapter;
  ai: StudioWeaverRegistry;
  weaver?: WorkflowWeaverController;
  propertyEditors: StudioActivityPropertyEditorContribution[];
  expressionEditors: StudioExpressionEditorContribution[];
  runRelatedLinks?: StudioWorkflowRunRelatedLinkContribution[];
  expressionTooling?: StudioExpressionToolingClient;
  expressionToolingIdentity?: ExpressionToolingCacheIdentity;
  /** The backend and principal whose activity copy record this editor uses; defaults to the expression tooling identity. */
  clipboardScope?: ActivityClipboardScope;
  runInputEditors: StudioWorkflowRunInputEditorContribution[];
  testStimulusEditors: StudioTestStimulusEditorContribution[];
  workflowDesignerPanels: StudioWorkflowDesignerPanelContribution[];
  autosaveEnabledByDefault?: boolean;
  operations?: {publishing:import("@elsa-workflows/studio-sdk").StudioContributionAvailability;testRuns:import("@elsa-workflows/studio-sdk").StudioContributionAvailability};
  onBack(): void;
}) {
  const [, refreshBpmnCapabilities] = useState(0);
  useEffect(() => {
    const refresh = () => refreshBpmnCapabilities(value => value + 1);
    window.addEventListener(studioBackendCapabilitiesChangedEvent, refresh);
    return () => window.removeEventListener(studioBackendCapabilitiesChangedEvent, refresh);
  }, []);
  const directPublisherAvailable = !!backendSession && !backendSession.disposed && evaluateBackendRequirements(backendSession,
    [{ id: "elsa.api.bpmn-publishing", contractVersion: "1", relations: ["bpmn-authored-publish"] }]).state === "available";
  const directServicePublisherAvailable = !!backendSession && !backendSession.disposed && evaluateBackendRequirements(backendSession,
    [{ id: "elsa.api.bpmn-publishing", contractVersion: "1", relations: ["bpmn-authored-service-publish"] }]).state === "available";
  const directClaimPublisherAvailable = !!backendSession && !backendSession.disposed && evaluateBackendRequirements(backendSession,
    [{ id: "elsa.api.bpmn-publishing", contractVersion: "1", relations: ["bpmn-authored-claim-publish"] }]).state === "available";
  const publicationUnavailableReason = operations?.publishing.state === "unavailable" ? operations.publishing.reason ?? "Publication is unavailable on this backend." : undefined;
  const [saveTemplateOpen, setSaveTemplateOpen] = useState(false);
  const [templateNavigationPending, setTemplateNavigationPending] = useState(false);
  const [templatesAvailable, setTemplatesAvailable] = useState(false);
  const [canvasToolsHost, setCanvasToolsHost] = useState<HTMLElement | null>(null);
  useEffect(() => {
    let active = true;
    void import("../workflowTemplates").then(module => module.workflowTemplatesPath(context)).then(path => { if (active) setTemplatesAvailable(!!path); }).catch(() => { if (active) setTemplatesAvailable(false); });
    return () => { active = false; };
  }, [context]);
  const expressionEditorSessionScope = useId();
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

  // The interdependent draft/scope/selection/test-run/artifact cluster now lives in an explicit reducer,
  // so each mutation (below) declares the transition it makes instead of cascading loose setState calls.
  const editableDoc = useWorkflowDocument();
  const { draft: editableDraft, testRun, publishedArtifactId } = editableDoc.state;
  const observation = useTestRunObservation({ context, testRun, onRunViewUpdated: editableDoc.updateTestRunView });
  const restoration = useTestRunRestoration({ context, definitionId, draft: editableDraft, testRun, onRestore: editableDoc.startTestRun });
  const testRunExpired = useTestRunExpired(testRun?.view, observation.status);
  const [error, setErrorState] = useState<WorkflowEditorError | null>(null);
  const setError = useCallback((value: WorkflowErrorInput) => setErrorState(normalizeWorkflowError(value)), []);
  const [status, setStatus] = useState("");
  const notificationScope = useMemo(() => ({ context, definitionId, documentAdapter }), [context, definitionId, documentAdapter]);
  const captureNotificationGuard = useNotificationGuard(notificationScope);
  const publishedRunNotification = useRef<(() => boolean) | null>(null);
  const [operation, setOperation] = useState<WorkflowEditorOperation>("idle");
  const [expandedPaletteCategories, setExpandedPaletteCategories] = useState<Set<string>>(() => new Set());
  const [paletteSearch, setPaletteSearch] = useState("");
  const [activeLeftPanelId, setActiveLeftPanelId] = useState("activities");
  const themeLayout = useStudioThemeLayout();
  const [activeRightPanelId, setActiveRightPanelId] = useState(requestedPanel === "artifacts" ? "artifacts" : "inspector");
  const [testDriveSetup, setTestDriveSetup] = useState<WorkflowTestDriveSetupState | null>(null);
  const [inspectorView, setInspectorView] = useState<"configuration" | "run-data">("configuration");
  const [activeInspectorTabId, setActiveInspectorTabId] = useState<ActivityInspectorTabId>("inputs");
  const [canvasView, setCanvasView] = useState<CanvasView>("designer");
  const [httpTestRequestActivityId, setHttpTestRequestActivityId] = useState<string | null>(null);
  const [validationPanelOpen, setValidationPanelOpen] = useState(false);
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
  const { persistedDraft, holdForReview, reviewHeld, saveDraft, flushPendingSave, saving, autosaveEnabled, setAutosaveEnabled, setAutosavePaused, markSaved } = useWorkflowPersistence({ context, documentAdapter, draft: editableDraft, autosaveEnabledByDefault, editDraft: editableDoc.editDraft, onSaveReconciled: acceptSavedDraft, setStatus, setError, lineageHold });
  const {
    details,
    setDetails,
    refreshCatalog,
    publicationStatus,
    reloadPublicationStatus,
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
  const editorDoc = usePinnedEditorDocument({ document: editableDoc, context, definitionId, catalog });
  const { draft, frames, selectedNodeId } = editorDoc.state;
  const commitNativeBlock = useWorkflowNativeBlockCommit(editorDoc, { prepareEdit, recordEdit, cancelPreparedEdit });
  const { loadDraft, editDraft, editDraftAndSelect, select, navigateToScope, resetToRoot, startTestRun, setPublishedArtifact } = editorDoc;
  // Debounced metadata saves still belong to the editable definition.
  const { updateDefinitionMeta: updateEditableDefinitionMeta, flushDefinitionMeta } = useDefinitionMetadata({ context, documentAdapter, details, setDetails, setStatus });
  useStudioWorkspaceTitle(details?.definition?.name, documentAdapter ? "Template" : undefined);
  const updateDefinitionMeta: typeof updateEditableDefinitionMeta = (...args) => { if (editorDoc.canEdit()) updateEditableDefinitionMeta(...args); };

  // Resolve the current scope + selection (designer mode, selected activity, descriptor/availability,
  // scoped-variable analysis) from the raw draft/frames/selection and the loaded catalog + descriptors.
  const {
    catalogByVersion,
    describeActivity,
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
  const canAddActivitiesToCanvas = scopeAllowsAuthoring && !editorDoc.pinned;
  const promotionCapabilities = useActivityAuthoringCapabilities(context);
  const promotionExpressionSupport = useMemo(() => composePromotionExpressionSupport(expressionEditors), [expressionEditors]);
  const directBpmnRoot = directPublisherAvailable && !documentAdapter && frames.length === 0
    && draft?.state.rootActivity?.structure?.kind === bpmnStructureKind;
  const elements = useMemo(() => isBpmnDesigner
    ? directBpmnRoot && !editorDoc.pinned ? [...bpmnPaletteElements, directHumanBpmnElement] : bpmnPaletteElements
    : emptyGraphElements, [directBpmnRoot, editorDoc.pinned, isBpmnDesigner]);
  const inlineSteps = authorsInline(themeLayout, isBpmnDesigner);
  const availableDesignerPanels = filterGraphAuthoringContributions(workflowDesignerPanels, "workflow-definition");
  const sidePanelLayout = useSidePanelLayout(undefined, {
    palettePresent: !inlineSteps || availableDesignerPanels.some(panel => panel.side === "left")
  });
  const { setInspectorCollapsed } = sidePanelLayout;
  useEffect(() => {
    if (requestedPanel !== "artifacts") return;
    setActiveRightPanelId("artifacts");
    setInspectorCollapsed(false);
  }, [requestedPanel, setInspectorCollapsed]);
  useEffect(() => {
    setActiveInspectorTabId(current =>
      resolveActivityInspectorTabId(current, inspectedSupportsScopedVariables, inspectedSlots.length > 0
        || Boolean(inspectedNode && getCollectionSlots(inspectedNode, catalogByVersion.get(inspectedNode.activityVersionId)).length)));
  }, [catalogByVersion, inspectedNode, inspectedSlots.length, inspectedSupportsScopedVariables]);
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
  const isOfferedActivity = useCallback((activity: ActivityCatalogItem) => isActivityOfferedInContext(activity, paletteContext), [paletteContext]);
  const paletteCatalog = useMemo(() => availablePaletteCatalog.filter(isOfferedActivity), [availablePaletteCatalog, isOfferedActivity]);
  const choicesForSlot = (owner: ActivityNode, slot: ChildSlot) => availablePaletteCatalog.filter(activity => isActivityOfferedInContext(activity,
    getActivityPaletteContext("workflow-definition", draft?.state.rootActivity, owner.nodeId, slot, catalogByVersion)));
  const paletteGroups = useMemo(() => groupActivityPalette(paletteCatalog), [paletteCatalog]);
  const filteredPaletteGroups = useMemo(() => {
    const term = paletteSearch.trim().toLowerCase();
    if (!term) return paletteGroups;
    const matches = paletteCatalog.filter(activity =>
      getActivityDisplay(activity).toLowerCase().includes(term) ||
      activity.activityTypeKey.toLowerCase().includes(term) ||
      (activity.category ?? "").toLowerCase().includes(term) ||
      (activity.description ?? "").toLowerCase().includes(term));
    return groupActivityPalette(matches);
  }, [paletteCatalog, paletteSearch, paletteGroups]);
  const busy = operation !== "idle" || editorDoc.pinned;
  const canRunTest = !!draft?.state.rootActivity && !busy && operations?.testRuns.state !== "unavailable";

  // Draft validation surface (#453): fetch server-derived validations after the draft settles (when the
  // backend advertises the relation), and combine them with the draft's reconciled errors and
  // designer-side structural checks so the editor panel agrees with the promotion gate.
  const draftValidations = useDraftValidations({ context, draft, persistedDraft, enabled: !documentAdapter });
  const publicationValidationRef = useRef<HTMLDivElement>(null);
  const [publicationPlacement, setPublicationPlacement] = useState<{ draftId: string; signature: string; errors: ValidationError[] } | null>(null);
  const authoredSignature = draft ? getDraftSignature(draft) : null;
  const publicationPlacementErrors = publicationPlacement && publicationPlacement.draftId === draft?.id && publicationPlacement.signature === authoredSignature
    ? publicationPlacement.errors : null;
  useEffect(() => {
    setPublicationPlacement(current => current && (current.draftId !== draft?.id || current.signature !== authoredSignature) ? null : current);
  }, [draft?.id, authoredSignature]);
  useEffect(() => {
    if (!publicationPlacementErrors) return;
    const frame = requestAnimationFrame(() => {
      publicationValidationRef.current?.scrollIntoView({ block: "nearest" });
      publicationValidationRef.current?.focus({ preventScroll: true });
    });
    return () => cancelAnimationFrame(frame);
  }, [publicationPlacementErrors]);
  const onPublicationPlacementRefused = useCallback((snapshot: WorkflowDraft, errors: ValidationError[]) => {
    setPublicationPlacement({ draftId: snapshot.id, signature: getDraftSignature(snapshot), errors });
    setValidationPanelOpen(true);
    setCanvasView("designer");
  }, []);

  // Executable-artifact export (#493, foundation #1304): available only when the workflow has a
  // published version and the server advertises the export relation, so a runtime-less or older server
  // simply renders no button.
  const executableArtifactExport = useExecutableArtifactExport({ context, definitionId, publishedArtifactId });
  const publishedExecutable = executableArtifactExport.target;
  // Live HTTP requests need only the published runtime artifact; they do not depend on export support.
  const publishedRuntimeExecutable = executableArtifactExport.publishedTarget;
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
    : "Publish this workflow to run it";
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
  const combinedValidationErrors = useMemo(
    () => humanizeValidationErrors(combineValidationErrors({
      draftErrors: draft?.validationErrors,
      serverErrors: draftValidations.available ? draftValidations.errors : null,
      structuralErrors: structuralValidationErrors,
      publicationErrors: publicationPlacementErrors,
      localErrors: localDraftValidation.errors
    }), activityLabels),
    [activityLabels, draft?.validationErrors, draftValidations.available, draftValidations.errors, localDraftValidation.errors, publicationPlacementErrors, structuralValidationErrors]);
  const collectLocalValidation = useCallback(async (snapshot: WorkflowDraft) => {
    return collectContributionDraftValidation(
      snapshot.state.rootActivity,
      contributionDraftValidationCollectors(propertyEditors, expressionEditors),
      catalogByVersion
    );
  }, [catalogByVersion, expressionEditors, propertyEditors]);
  const findRisksAction = findAiAction(ai, "weaver.workflows.find-draft-risks");
  const proposeUpdateAction = findAiAction(ai, "weaver.workflows.propose-update");
  const explainVersionAction = findAiAction(ai, "weaver.workflows.explain-version");
  const versionWeaver = useMemo(() => ({ ai, controller: weaver, explainAction: explainVersionAction }), [ai, explainVersionAction, weaver]);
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
    readOnly: editorDoc.pinned,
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
  const runSelection = useAttachedExecutionSelection({ context, attachmentId: JSON.stringify([testRun?.view.testRunId, testRun?.view.artifactId, testRun?.draftSignature]),
    workflowExecutionId: testRun?.view.workflowExecutionId ?? "", nodeId: inspectedNode?.nodeId ?? null,
    observationRevision: observation.revision, canvasOwnerId: scopeOwner?.nodeId, visibleNodeIds: authoringNodes.map(node => node.data.runtimeNodeId ?? node.id), activityCatalog: catalog,
    enabled: Boolean(observation.details && testRun?.snapshot && testRun.endpointContext === context && draft && testRun.draftSignature === getDraftSignature(draft)
      && testRun.view.definitionId === definitionId && testRun.snapshot.definitionId === definitionId) });
  const runScope = [...runSelection.scopes].reverse().find(item => item.execution.authoredActivityId === scopeOwner?.nodeId)?.execution;
  const runCanvas: ReturnType<typeof useEditorRunCanvas> = useEditorRunCanvas({ context, definitionId, testRun, observation, snapshotView: editorDoc.pinned, draftSignature: editableDraft ? getDraftSignature(editableDraft) : "", catalog, nodes: authoringNodes, edges: authoringEdges, mode: scope?.slot.mode, selectedNodeId,
    ancestorId: runScope?.activityExecutionId, selectedExecution: runSelection.execution, prepared: runSelection.prepared?.canvas,
    onOpenIncident: (incidentId, targetNodeId) => {
      const incident = runCanvas.details?.incidents?.find(item => item.incidentId === incidentId);
      const execution = runCanvas.activities.find(item => item.activityExecutionId === incident?.activityExecutionId);
      const nodeId = targetNodeId ?? (execution ? authoringNodes.find(node => (node.data.runtimeNodeId ?? node.id) === execution.authoredActivityId)?.id : null);
      if (execution && nodeId && runCanvas.graph) {
        runSelection.queue(execution, runCanvas.graph, value => {
          const item = catalog.find(candidate => candidate.activityTypeKey === value.activityType);
          return item ? getActivityDisplay(item) : value.activityType;
        }, execution.authoredActivityId);
        select(nodeId);
      } else {
        select(nodeId ?? null);
        runSelection.unavailable();
      }
      setInspectorView("run-data"); setActiveRightPanelId("inspector"); setInspectorCollapsed(false);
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
  const edges = runCanvas.edges;
  // An expired Test Run cannot be read any more, so the Inspector stops offering its run data.
  const runDataOffered = runCanvas.eligible && !testRunExpired;
  // Selecting an activity while a run is attached reveals the Inspector and keeps the activity view the
  // author chose (#4845).
  const revealEditorInspector = () => {
    if (runCanvas.attached) { setActiveRightPanelId("inspector"); setInspectorCollapsed(false); }
  };
  const selectEditorNode = (nodeId: string | null) => {
    select(nodeId);
    revealEditorInspector();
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
    duplicate: duplicateSelectedActivities,
    contextMenu: activityContextMenu,
    openContextMenu: openActivityContextMenu,
    closeContextMenu: closeActivityContextMenu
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
    select: nodeId => {
      select(nodeId);
      if (nodeId) queueCanvasNodeFocus(nodeId);
    },
    setStatus,
    storageScope: clipboardScope
  });

  const onNodesDelete = useCallback((deletedNodes: Parameters<typeof deleteNodes>[0]) => {
    flushPendingHistory();
    deleteNodes(deletedNodes);
  }, [deleteNodes, flushPendingHistory]);
  const deleteCanvasNode = useCallback((nodeId: string) => {
    const node = nodes.find(candidate => candidate.id === nodeId);
    if (!node) return;
    onNodesDelete([node]);
    if (nodes.length === 1) canvasRef.current?.focus({ preventScroll: true });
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
  useWorkflowGraphOperationBatch({ draft: editableDraft, details, catalog, document: editorDoc, controller: weaver, holdForReview, reviewHeld, canEdit: editorDoc.canEdit, setStatus, setError, history: batchHistory,
    resourceType: documentAdapter?.weaverResource?.resourceType });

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

  // Mirror the live design onto window for Weaver's out-of-band tooling.
  useWorkflowContextBridge({ controller: weaver, clientId: ai.clientId, details, draft, selectedNode, selectedNodeId, selectedDescriptor, inspectedNode, inspectedDescriptor, inspectedIsScopeOwner, catalogByVersion, historical: editorDoc.pinned, validationErrors: combinedValidationErrors,
    weaverResource: documentAdapter?.weaverResource });

  // Memoized so contributed panels get a stable context identity and can bail out of re-renders
  // (React.memo / effect deps) while the editor re-renders for unrelated reasons.
  const panelContext = useMemo<WorkflowDesignerPanelContext | null>(() => {
    if (!details || !draft) return null;
    return {
      definition: details.definition,
      draft,
      selectedActivity: selectedNode,
      selectedActivityDescriptor: selectedDescriptor,
      selectedActivitySlots: selectedSlots,
      inspectedActivity: inspectedNode,
      inspectedActivityDescriptor: inspectedDescriptor,
      inspectedActivitySlots: inspectedSlots,
      inspectedIsScopeOwner,
      catalog,
      currentScopeOwner: scopeOwner,
      frames
    };
  }, [catalog, details, draft, frames, inspectedDescriptor, inspectedIsScopeOwner, inspectedNode, inspectedSlots, scopeOwner, selectedDescriptor, selectedNode, selectedSlots]);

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
    setPublishedArtifact,
    setOperation,
    setStatus,
    setError,
    setActiveRightPanelId,
    setInspectorCollapsed,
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

  const editorRootRef = useRef<HTMLElement | null>(null);

  useEffect(() => {
    const handleKeyDown = (event: KeyboardEvent) => {
      if (templateNavigationPending || canvasView !== "designer" || editorDoc.pinned) return;
      if (!(event.metaKey || event.ctrlKey)) return;
      const clipboardShortcut = matchActivityClipboardShortcut(event);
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
        return;
      }
      if (isWorkflowEditorKeyboardTarget(event)) return;
      const key = event.key.toLowerCase();
      if (key === "z" && !event.shiftKey) {
        event.preventDefault();
        undo();
      } else if ((key === "z" && event.shiftKey) || key === "y") {
        event.preventDefault();
        redo();
      }
    };

    window.addEventListener("keydown", handleKeyDown, true);
    return () => window.removeEventListener("keydown", handleKeyDown, true);
  }, [templateNavigationPending, canvasView, copySelectedActivities, duplicateSelectedActivities, editorDoc.pinned, pasteCopiedActivities, undo, redo]);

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
    setActiveRightPanelId("inspector");
    setInspectorView("configuration");
    setActiveInspectorTabId("slots");
    setInspectorCollapsed(false);
  }, [flushPendingHistory, canAddActivitiesToCanvas, catalogByVersion, editDraft, nodes, select, setInspectorCollapsed]);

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
      duplicate: nodeId => { duplicateSelectedActivities([nodeId]); },
      delete: deleteCanvasNode,
      setWorkflowStart,
      setAsStartNode: isFlowchartScope ? setStartNode : undefined
    };
  }, [
    canAddActivitiesToCanvas,
    canCreateActivityFromPort,
    deleteCanvasNode,
    duplicateSelectedActivities,
    isBpmnDesigner,
    isFlowchartScope,
    isUnsupportedDesigner,
    openAddStepMenu,
    selectedCanvasNodeIds,
    setStartNode,
    setWorkflowStart
  ]);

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
    if (editorDoc.pinned || !selectedBpmnElement || !decisionCatalogItem) return;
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
    readOnly: editorDoc.pinned,
    directHumanAvailable: directBpmnRoot,
    directHumanClaimsAvailable: directBpmnRoot && directClaimPublisherAvailable,
    directServiceSession: directBpmnRoot && directServicePublisherAvailable ? backendSession : undefined,
    directServiceDocumentId: draft ? `${definitionId}:${draft.id}` : undefined,
    directServiceModelInputs: readWorkflowInputs(draft?.state.inputs),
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

  const { versionChange, openVersionChange, cancelVersionChange, applyVersionChange, saveFromToolbar, saveAndGoBack } = useWorkflowEditorSaveCommands({
    draft, canEdit: editorDoc.canEdit, lineage: lineageHold.lineage, saveDraft, loadDraft, save, flushDefinitionMeta, onBack,
    setAutosavePaused, setError, setStatus, setNavigationPending: setTemplateNavigationPending, recommendation: inspectedRecommendation
  });

  // Navigates the designer to the activity that owns an invalid scoped variable reference so the
  // author can deliberately re-pick a variable in its scope. We never auto-retarget (ADR-0027). The
  // path follows planSlotNavigation's breadcrumb conventions, so landing here reads exactly like
  // having navigated through slot entry.
  const repairVariableReference = useCallback((nodeId: string | null) => {
    if (!nodeId) return;
    const currentRoot = draft?.state.rootActivity;
    if (!currentRoot) return;
    const target = resolveWorkflowActivityCanvasTarget(currentRoot, nodeId, activity => {
      const item = catalogByVersion.get(activity.activityVersionId);
      return item ? getActivityDisplay(item) : activity.nodeId;
    }, catalogByVersion);
    if (!target) return;
    setCanvasView("designer");
    navigateToScope(target.frames, target.canvasNodeId);
    setInspectorCollapsed(false);
  }, [draft?.state.rootActivity, catalogByVersion, setInspectorCollapsed, navigateToScope]);

  // "Go to" for a validation error: a compensation scope row's path selects that row's activity inside the scope.
  const goToValidationNode = useCallback((nodeId: string, path?: string) => {
    const currentRoot = draft?.state.rootActivity;
    const scope = currentRoot ? findActivityNode(currentRoot, nodeId, catalogByVersion) : null;
    const compensationTarget = compensationValidationTarget(scope, path);
    const targetNodeId = compensationTarget ?? nodeId;
    const targetPath = parseValidationErrorPath(path);
    setValidationPanelOpen(true);
    setActiveRightPanelId("inspector");
    setInspectorView("configuration");
    setActiveInspectorTabId("inputs");
    if (!compensationTarget && targetPath.bag === "inputs" && targetPath.referenceKey) {
      setValidationFocus({ nodeId: targetNodeId, inputKey: targetPath.referenceKey, request: ++validationFocusRequest.current });
    }
    repairVariableReference(targetNodeId);
  }, [draft?.state.rootActivity, catalogByVersion, repairVariableReference]);

  // Spec 1222 FR-021/FR-022: a committed variable rename updates the scripts that read the variable and lists the
  // references to repair by hand. Container variables are renamed in the inspector (scope = the inspected node); the
  // Variables tab re-provides the workflow scope.
  const variableRename = useVariableRename({ context, state: draft?.state, catalog: catalogByVersion, updateState: updateDraftState });
  const inspectorRenameScope = useMemo(
    () => documentAdapter || !inspectedNode ? null : { scopeId: inspectedNode.nodeId, onVariableRenamed: variableRename.onVariableRenamed },
    [documentAdapter, inspectedNode, variableRename.onVariableRenamed]);
  const variableRenameLabel = useCallback((nodeId: string, inputKey: string) => {
    const node = findActivityNode(draft?.state.rootActivity, nodeId, catalogByVersion);
    if (!node) return { activity: nodeId, input: inputKey };
    const item = catalogByVersion.get(node.activityVersionId);
    const input = describeActivity(node)?.inputs.find(candidate => candidate.name.toLowerCase() === inputKey.toLowerCase());
    return {
      activity: resolveActivityLabel(
        draft?.activityPresentation?.find(record => record.nodeId === nodeId),
        item,
        item?.activityTypeKey ?? node.activityVersionId),
      input: input ? input.displayName || input.name : inputKey
    };
  }, [draft?.state.rootActivity, draft?.activityPresentation, catalogByVersion, describeActivity]);
  // Selects the activity and moves focus into the flagged input's editor once the inspector shows it. An input the
  // inspector does not list (a structure-owned one, such as a Switch case condition) leaves focus on the activity.
  const goToRenamedReference = useCallback((nodeId: string, inputKey: string) => {
    setCanvasView("designer");
    repairVariableReference(nodeId);
    setActiveInspectorTabId("inputs");
    const label = variableRenameLabel(nodeId, inputKey).input;
    let attempts = 0;
    const focusInput = () => {
      const row = [...(editorRootRef.current?.querySelectorAll<HTMLElement>(".wf-property-row") ?? [])]
        .find(candidate => candidate.getAttribute("aria-label") === `${label} property`);
      const target = row && [...row.querySelectorAll<HTMLElement>("button, input, textarea, select, [contenteditable='true']")]
        .find(element => !element.closest(".wf-property-row-header, .studio-field-caption-actions, .studio-form-adornment") && !element.matches(":disabled"));
      if (target) target.focus();
      else if (++attempts < 30) requestAnimationFrame(focusInput);
    };
    requestAnimationFrame(focusInput);
  }, [repairVariableReference, variableRenameLabel]);
  // Dismissing removes the focused button; focus returns to the editor view tabs rather than the page.
  const dismissVariableRename = useCallback(() => {
    variableRename.dismiss();
    editorRootRef.current?.querySelector<HTMLElement>("[role='tablist'][aria-label='Editor view tabs'] [role='tab'][aria-selected='true']")?.focus();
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
    revealActivity: repairVariableReference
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

  if (!details) {
    return (
      <div className="wf-empty wf-editor-empty" role={error ? "alert" : "status"}>
        {error?.message ? <>
          <p>{error.message}</p>
          <p>Selected workflow definition: <code>{definitionId}</code></p>
        </> : <p>Loading workflow editor…</p>}
        {error ? <div className="wf-actions wf-empty-actions">
          <button type="button" onClick={retryLoad}>Retry loading this workflow</button>
          <button type="button" onClick={onBack}>Browse workflows</button>
        </div> : null}
      </div>
    );
  }

  if (!draft) {
    return (
      <div className="wf-empty wf-editor-empty" role={error ? "alert" : "status"}>
        <p>This workflow definition has no current draft.</p>
        <p>Selected workflow definition: <code>{definitionId}</code></p>
        {error?.message ? <p>{error.message}</p> : null}
        <div className="wf-actions wf-empty-actions">
          <button type="button" onClick={retryLoad}>Reload this workflow</button>
          <button type="button" onClick={onBack}>Browse workflows</button>
        </div>
      </div>
    );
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

  const visibleStatus = renderedTestRun && status.startsWith("Test run") ? "" : status;
  const openWorkflowRun = (workflowExecutionId: string, initialTab?: "issues") => {
    const tabQuery = initialTab ? `?tab=${encodeURIComponent(initialTab)}` : "";
    window.history.pushState({}, "", qualifyStudioBackendPath(`/workflows/instances/${encodeURIComponent(workflowExecutionId)}${tabQuery}`));
    window.dispatchEvent(new PopStateEvent("popstate"));
  };
  const contributedPanelTabs = availableDesignerPanels
    .map(panel => {
      const ContributedPanel = panel.component;
      return {
        id: panel.id,
        title: panel.title,
        side: panel.side,
        order: panel.order ?? 500,
        icon: null,
        render: () => panelContext && <ContributedPanel context={panelContext} />
      };
    });
  const leftPanelTabs: WorkflowEditorPanelTab[] = [
    ...(inlineSteps ? [] : [{
      id: "activities",
      title: elements.length ? "Elements" : "Activities",
      order: 0,
      icon: <Boxes size={15} />,
      render: () => (
        <>
          <ActivityPalettePanel
            paletteSearch={paletteSearch}
            onSearchChange={setPaletteSearch}
            groups={filteredPaletteGroups}
            elements={elements}
            disabled={!canAddActivitiesToCanvas}
            onElementClick={onElementClick}
            onElementDragStart={onElementDragStart}
            onElementDragEnd={onElementDragEnd}
            onElementPointerDown={onElementPointerDown}
            expandedCategories={expandedPaletteCategories}
            onToggleCategory={togglePaletteCategory}
            onActivityClick={isCompensationScopeCanvas ? addCompensationStepFromPalette : onPaletteClick}
            onActivityDragStart={onPaletteDragStart}
            onActivityDragEnd={onPaletteDragEnd}
            onActivityPointerDown={onPalettePointerDown}
          />
        </>
      )
    }]),
    ...contributedPanelTabs.filter(tab => tab.side === "left")
  ].sort(compareWorkflowPanelTabs);
  const rightPanelTabs: WorkflowEditorPanelTab[] = [
    {
      id: "inspector",
      title: "Inspector",
      order: 0,
      icon: <ListTree size={15} />,
      render: () => <>
        {runDataOffered ? <div className="wf-attached-inspector-views"><PanelTabList label="Activity view" activeTabId={inspectorView} onSelect={value => setInspectorView(value as "configuration" | "run-data")}
          tabs={[{ id: "configuration", title: "Configuration", order: 0, icon: null, render: () => null }, { id: "run-data", title: "Run data", order: 1, icon: null, render: () => null }]} /></div> : null}
        {inspectorView === "run-data" && runDataOffered ? <div className="wf-inspector-tab-panel">
          <React.Suspense fallback={<p role="status">Loading activity inspection…</p>}>
            <AttachedRunActivityInspector observationRevision={observation.revision} backendSession={backendSession} runRelatedLinks={runRelatedLinks} context={context} canvas={runCanvas} selection={runSelection} activityId={inspectedNode?.nodeId ?? null}
              ownerId={scopeOwner?.nodeId ?? null} catalog={catalog} expressionEditors={expressionEditors} onEnter={execution => {
                const root = draft.state.rootActivity;
                const node = root ? findActivityNode(root, execution.authoredActivityId, catalogByVersion) : null;
                const firstChild = node ? getChildSlots(node, catalogByVersion)[0]?.activities[0] : null;
                const path = root ? findNodeScopePath(root, firstChild?.nodeId ?? execution.authoredActivityId, activity => { const item = catalogByVersion.get(activity.activityVersionId); return item ? getActivityDisplay(item) : activity.nodeId; }, catalogByVersion) : null;
                if (path) navigateToScope(path, firstChild?.nodeId ?? execution.authoredActivityId);
              }} />
          </React.Suspense>
        </div> : bpmnInspectorProps && !selectedNode ? (
        <BpmnElementInspector {...bpmnInspectorProps} />
      ) : (
        <VariableRenameContext.Provider value={inspectorRenameScope}>
        <InspectorPanel
          bpmnRoutingPanel={bpmnInspectorProps && selectedNode ? <BpmnElementConfiguration {...bpmnInspectorProps} showElementName={false} /> : undefined}
          bpmnDetailsPanel={bpmnInspectorProps && selectedNode ? <BpmnElementNameField element={bpmnInspectorProps.element} onChangeElement={bpmnInspectorProps.onChangeElement} readOnly={bpmnInspectorProps.readOnly} label="BPMN element name" /> : undefined}
          key={inspectedNode?.nodeId ?? "no-activity"}
          context={context}
          readOnly={editorDoc.pinned}
          draftId={draft.id}
          expressionTooling={resolvedExpressionTooling}
          expressionEditorSessionScope={expressionEditorSessionScope}
          workflowState={draft.state}
          selectedNode={inspectedNode}
          selectedNodeLabel={inspectedLabel}
          selectedActivityType={inspectedNode ? (inspectedDescriptor?.typeName ?? catalogByVersion.get(inspectedNode.activityVersionId)?.activityTypeKey ?? "Unknown") : ""}
          selectedPresentation={inspectedPresentation}
          selectedDescriptor={inspectedDescriptor}
          selectedNodeAvailability={inspectedNodeAvailability}
          selectedReusableDefinitionId={inspectedReusableDefinitionId}
          selectedReusableSemanticVersion={inspectedCatalogItem?.activityDefinitionVersion}
          selectedReusableVersion={inspectedReusableVersion.data}
          selectedReusableVersionStatus={!inspectedReusableDefinitionId
            ? "idle"
            : inspectedReusableVersion.isPending
              ? "loading"
              : inspectedReusableVersion.isError
                ? "failed"
                : "ready"}
          selectedRecommendedVersion={inspectedRecommendation}
          selectedSlots={inspectedSlots}
          inspectingScopeOwner={inspectedIsScopeOwner}
          catalog={availablePaletteCatalog}
          choicesForSlot={choicesForSlot}
          placementNotice={selectedNode ? activityPaletteNotice(inspectedCatalogItem, paletteContext) : undefined}
          catalogByVersion={catalogByVersion}
          selectedSupportsScopedVariables={inspectedSupportsScopedVariables}
          propertyEditors={propertyEditors}
          expressionEditors={expressionEditors}
          expressionDescriptors={expressionDescriptors}
          expressionDescriptorStatus={expressionDescriptorStatus}
          descriptorStatus={descriptorStatus}
          onRetryExpressionDescriptors={() => { void reloadExpressionDescriptors(); }}
          scopedVariableAnalysis={scopedVariableAnalysis}
          activityDataSelection={activityDataSelection}
          focusInputKey={validationFocus && inspectedNode && validationFocus.nodeId === inspectedNode.nodeId ? validationFocus.inputKey : undefined}
          focusInputRequest={validationFocus && inspectedNode && validationFocus.nodeId === inspectedNode.nodeId ? validationFocus.request : undefined}
          activeTabId={activeInspectorTabId}
          onActiveTabChange={setActiveInspectorTabId}
          onSelectedActivityChange={updateSelectedActivity}
          onSelectedStructureChange={updateSelectedStructure}
          onSelectedPresentationChange={updateSelectedPresentation}
          onChangeReusableVersion={openVersionChange}
          onEnterSlot={enterSlotScope}
          onReplaceSlotActivity={replaceSlotActivity}
          isStartNode={isFlowchartScope && inspectedNode ? inspectedNode.nodeId === flowchartStartNodeId : undefined}
          onSetAsStartNode={isFlowchartScope ? setStartNode : undefined}
          httpTestRequest={inspectedIsHttpEndpoint ? {
            available: !!publishedRuntimeExecutable?.artifactId,
            onOpen: () => { if (inspectedNode) setHttpTestRequestActivityId(inspectedNode.nodeId); }
          } : undefined}
        />
        </VariableRenameContext.Provider>
      )}
      </>
    },
    {
      id: "runtime",
      title: "Runtime",
      order: 5,
      icon: <Play size={15} />,
      render: () => <WorkflowRuntimePanel testRun={testRun} context={context} observation={observation} currentDraftSignature={draft ? getDraftSignature(draft) : ""} stimulusEditors={testStimulusEditors} publishedEquivalent={publishedEquivalent} onOpenRun={openWorkflowRun} activityLabels={activityLabels} onRunViewUpdated={editorDoc.updateTestRunView} onWaitDraftUpdated={editorDoc.updateTestRunWaitDraft} executionControls={renderedTestRun ? <AttachedTestRunControls expired={testRunExpired} canvas={{ ...runCanvas,
          attach: () => { if (!runCanvas.stale || editorDoc.showSnapshot()) { runCanvas.attach(); setInspectorView("run-data"); } },
          detach: () => { editorDoc.returnToEditing(); runCanvas.detach(); } }} /> : restoration.receipt ? <div className="wf-attached-test-run" role="group" aria-label="Previous Test Run">
          {restoration.expired ? <span role="status">The previous Test Run has expired. Start a new Test Run to test this draft.</span> : <>
            <span>Restore the previous Test Run after verifying the saved design and current access.</span>
            <button type="button" disabled={restoration.pending} onClick={() => void restoration.restore()}>{restoration.pending ? "Verifying Test Run…" : "Restore Test Run"}</button>
            {restoration.receipt.workflowExecutionId ? <button type="button" onClick={() => openWorkflowRun(restoration.receipt!.workflowExecutionId!)}>Open run</button> : null}
          </>}
          <button type="button" onClick={restoration.dismiss}>Dismiss</button>
          {restoration.message && !restoration.expired ? <span role="status">{restoration.message}</span> : null}
        </div> : null} />
    },
    {
      id: "test-drive",
      title: "Test Run",
      order: 6,
      icon: <Play size={15} />,
      render: () => (
        <LazyWorkflowTestDrivePanel
          context={context}
          draft={draft}
          runInputEditors={runInputEditors}
          stimulusEditors={testStimulusEditors}
          setupState={testDriveSetup}
          onSetupStateChange={setTestDriveSetup}
          busy={busy}
          onStart={runTestDrive}
          onUpdateRun={updateTestDriveResult}
        />
      )
    },
    {
      id: "artifacts",
      title: "Artifacts",
      order: 10,
      icon: <Package size={15} />,
      render: () => (
        <WorkflowArtifactsPanel
          context={context}
          ai={ai}
          runInputEditors={runInputEditors}
          definitionId={details.definition.id}
          publishedArtifactId={publishedArtifactId}
          onPublicationChanged={reloadPublicationStatus}
        />
      )
    },
    ...contributedPanelTabs.filter(tab => tab.side === "right")
  ].filter(tab => !documentAdapter || !["runtime", "test-drive", "artifacts"].includes(tab.id)).sort(compareWorkflowPanelTabs);
  const activeLeftPanel = leftPanelTabs.find(tab => tab.id === activeLeftPanelId) ?? leftPanelTabs[0];
  const activeRightPanel = rightPanelTabs.find(tab => tab.id === activeRightPanelId) ?? rightPanelTabs[0];
  const canvasViewTabs: StudioTabItem[] = [
    { id: "designer", label: "Designer", icon: <WorkflowIcon size={14} />, panelIndex: null },
    { id: "code", label: "Code", icon: <Code2 size={14} />, panelIndex: null },
    { id: "properties", label: "Properties", icon: <SlidersHorizontal size={14} />, panelIndex: null },
    { id: "variables", label: "Variables", icon: <Variable size={14} />, panelIndex: null },
    { id: "inputs", label: "Inputs", icon: <LogIn size={14} />, panelIndex: null },
    { id: "outputs", label: "Outputs", icon: <LogOut size={14} />, panelIndex: null },
    { id: "versions", label: "Versions", icon: <History size={14} />, panelIndex: null }
  ];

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
      if (!editorDoc.canEdit() || editorDoc.pinned || (!documentAdapter && !persistedDraft)) return { state: "unavailable", messages: ["Candidate validation is unavailable for this resource."] };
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

  const hasUnsavedChanges = !documentAdapter && !!editableDraft && !!persistedDraft
    && getDraftSignature(editableDraft) !== getDraftSignature(persistedDraft);

  return (
    <section ref={editorRootRef} className="wf-editor" data-studio-workflow-editor="" data-studio-workspace-backdrop="none" inert={templateNavigationPending} aria-busy={templateNavigationPending}>
      <WorkflowEditorToolbar
        templateMode={!!documentAdapter}
        name={details.definition.name}
        publicationStatus={publicationStatus}
        hasUnsavedChanges={hasUnsavedChanges}
        status={visibleStatus}
        saving={saving}
        busy={busy}
        autosaveEnabled={autosaveEnabled}
        onAutosaveChange={setAutosaveEnabled}
        canUndo={canUndoNow && !editorDoc.pinned}
        canRedo={canRedoNow && !editorDoc.pinned}
        canAutoLayout={canAutoLayout && !editorDoc.pinned}
        onUndo={() => { if (!editorDoc.pinned) undo(); }}
        onRedo={() => { if (!editorDoc.pinned) redo(); }}
        onAutoLayout={autoLayout}
        canvasToolsSlot={setCanvasToolsHost}
        onBack={() => {
          if (!documentAdapter || !editableDraft) { onBack(); return; }
          if (templateNavigationPending) return;
          saveAndGoBack(editableDraft);
        }}
        onSave={saveFromToolbar}
        directBpmnPublication={directBpmnRoot && backendSession ? <DirectBpmnPublishAction
          key={`${backendSession.key}:${definitionId}`} onOpenProcesses={onOpenBpmnProcesses} session={backendSession} definitionId={definitionId} draft={draft}
          busy={busy} readOnly={editorDoc.pinned} saveDraft={saveDraft} lineage={lineageHold.lineage} flushMetadata={flushDefinitionMeta}
          setPaused={setAutosavePaused} setBusy={value => setOperation(value ? "publishing" : "idle")}
          setStatus={setStatus} setError={setError} reload={reload} /> : undefined}
        publicationUnavailableReason={publicationUnavailableReason}
        onPublish={mode => { if (operations?.publishing.state !== "unavailable") void preparePublication(mode); }}
        onRunPublished={() => { void runPublishedWorkflow(); }}
        canRunPublished={canRunPublished}
        runPublishedTitle={runPublishedTitle}
        onRun={() => { if (operations?.testRuns.state !== "unavailable") void run(); }}
        canRun={canRunTest}
        runTitle={operations?.testRuns.state === "unavailable" ? operations.testRuns.reason ?? "Test runs are unavailable on this backend." : draft.state.rootActivity ? "Run a transient test of the current design" : "Add a root activity before running"}

        moreActions={documentAdapter ? [{ label: "Document", actions: [{ label: "Save a copy", icon: <Boxes size={15} />, onSelect: () => setSaveTemplateOpen(true) }, { label: "Export JSON", icon: <Download size={15} />, onSelect: exportJson }] }] : [
          ...(templatesAvailable ? [{ label: "Templates", actions: [{ label: "Save as template", icon: <Boxes size={15} />, disabled: busy, onSelect: () => setSaveTemplateOpen(true) }] }] : []),
          {
            label: "Weaver",
            actions: [
              ...(findRisksAction ? [{
                label: "Review risks",
                icon: <Sparkles size={15} />,
                disabled: busy || !aiProviderAvailable,
                title: aiProviderAvailable ? "Ask Weaver to review this draft for risks" : weaverUnavailableTitle,
                onSelect: () => dispatchAiAction(ai, findRisksAction, { definition: details.definition, draft })
              }] : []),
              ...(proposeUpdateAction ? [{
                label: "Propose update",
                icon: <Sparkles size={15} />,
                disabled: busy || !aiProviderAvailable,
                title: aiProviderAvailable ? "Ask Weaver to propose a reviewed update" : weaverUnavailableTitle,
                onSelect: () => dispatchAiAction(ai, proposeUpdateAction, { definition: details.definition, draft })
              }] : [])
            ]
          },
          {
            label: "Import & export",
            actions: [
              { label: "Export JSON", icon: <Download size={15} />, onSelect: exportJson },
              ...(executableArtifactExport.supported ? [{
                label: operation === "exportingArtifact" ? "Exporting artifact…" : "Export artifact",
                icon: <PackageOpen size={15} />,
                disabled: busy || !publishedExecutable,
                title: publishedExecutable
                  ? "Download the compiled executable artifact for a runtime engine"
                  : "Publish this workflow first: only a published version has a compiled executable artifact",
                onSelect: () => void exportExecutableArtifact()
              }] : []),
              ...(canUseBpmnInterchange ? [
                {
                  label: "Import BPMN",
                  icon: <Upload size={15} />,
                  disabled: busy,
                  title: "Import a BPMN 2.0 document, replacing this process",
                  onSelect: () => bpmnFileInputRef.current?.click()
                },
                {
                  label: "Export BPMN",
                  icon: <Download size={15} />,
                  title: "Export as BPMN 2.0 XML with diagram interchange",
                  onSelect: () => void exportBpmn()
                }
              ] : [])
            ]
          }
        ]}
      />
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

      {saveTemplateOpen ? <React.Suspense fallback={<p role="status">Loading template dialog…</p>}><SaveWorkflowTemplateDialog context={context} draft={draft} name={details.definition.name + (documentAdapter ? " copy" : "")} description={details.definition.description} onClose={() => setSaveTemplateOpen(false)} /></React.Suspense> : null}
      {!documentAdapter && publishedRun.pending ? <WorkflowRunInputDialog
        inputs={publishedRun.pending.inputs}
        editors={runInputEditors}
        busy={!!publishedRun.runningArtifactId}
        returnFocusTo={publishedRun.pending.opener}
        onSubmit={inputs => { void publishedRun.confirm(inputs); }}
        onCancel={publishedRun.cancel}
      /> : null}
      {error ? (
        <WorkflowAlert
          error={error}
          onDismiss={() => setError("")}
          scope={notificationScope}
          onCopied={label => {
            setStatus(current => current === `Could not copy ${label}.` ? "" : current);
            notifySuccess(`${label} copied.`);
          }}
          onCopyFailed={label => setStatus(`Could not copy ${label}.`)}
        />
      ) : null}

      {versionChange ? (
        <React.Suspense fallback={<p role="status">Loading exact version review…</p>}>
          <ActivityVersionChangeDialog
            context={context}
            draft={draft}
            occurrence={versionChange.occurrence}
            current={versionChange.current}
            recommendation={versionChange.recommendation}
            onApply={applyVersionChange}
            onCancel={cancelVersionChange}
          />
        </React.Suspense>
      ) : null}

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
        <React.Suspense fallback={<p role="status">Loading HTTP request tool…</p>}>
          <HttpTestRequestDialog
            context={context}
            open
            artifactId={publishedRuntimeExecutable?.artifactId ?? null}
            authoredActivityId={httpTestRequestActivityId}
            onClose={() => setHttpTestRequestActivityId(null)}
            publicationUnavailableReason={publicationUnavailableReason}
            onPublishDraft={() => {
              setHttpTestRequestActivityId(null);
              void preparePublication("review");
            }}
            onOpenPublishedVersion={() => {
              setHttpTestRequestActivityId(null);
              openPublishedExecutable();
            }}
          />
        </React.Suspense>
      ) : null}

      {expressionValidationWarning ? (
        <StudioDialog open role="alertdialog" title="Expression validation is unavailable" onClose={cancelUnavailableExpressionValidation}
          dismissOnOutsideClick={false}
          description="The backend cannot currently verify every expression. No known blocking error was found, but this Test Run may fail. Proceed only if you accept that risk."
          footer={<StudioDialogFooter onCancel={cancelUnavailableExpressionValidation} confirmLabel="Proceed with Test Run"
            confirmType="button" onConfirm={() => { void confirmUnavailableExpressionValidation(); }} />} />
      ) : null}

      <GraphAuthoringWorkbench
        resourceKind="workflow-definition"
        layout={sidePanelLayout}
        palette={activeLeftPanel ? {
          ariaLabel: elements.length ? "Elements panel" : "Activities panel",
          tabLabel: elements.length ? "Elements panel tabs" : "Activities panel tabs",
          tabs: leftPanelTabs,
          activeTabId: activeLeftPanel.id,
          onSelect: setActiveLeftPanelId
        } : undefined}
        canvas={<section className="wf-canvas-shell" aria-label="Workflow designer canvas">
          <div className="wf-canvas-tabs">
            <StudioTabs
              tabs={canvasViewTabs}
              activeTab={canvasView}
              onSelect={tabId => setCanvasView(tabId as CanvasView)}
              ariaLabel="Editor view tabs"
              compact
            />
          </div>
          {canvasView === "code" ? (
            <WorkflowCodeView draft={editableDraft ?? draft} inspectionSnapshot={editorDoc.pinned ? draft : undefined} onApply={applyEditedJson} />
          ) : canvasView === "properties" ? (
            <WorkflowPropertiesView
              details={details}
              draft={draft}
              context={context}
              organization={!documentAdapter && <React.Suspense fallback={null}>
                <WorkflowOrganizationButton context={context} definitionId={details.definition.id} name={details.definition.name} onSaved={() => notifySuccess("Workflow organization updated")} />
              </React.Suspense>}
              readOnly={editorDoc.pinned}
              onStateChange={updateDraftState}
              onDefinitionMetaChange={updateDefinitionMeta}
            />
          ) : canvasView === "versions" ? (
            <div className="wf-properties-view wf-versions-view">
              <section className="wf-properties-section">
                <h3>Versions</h3>
                <WorkflowVersionHistory
                  definitionId={details.definition.id}
                  versions={details.versions ?? []}
                  latestVersionId={details.definition.latestVersionId}
                  publishedVersionId={details.definition.publishedVersionId}
                  workingDraft={Boolean(details.draft) && !editorDoc.pinned}
                  workingDraftSourceVersion={details.definition.draftSourceVersion}
                  loadVersion={versionId => getWorkflowDefinitionVersion(context, versionId)}
                  weaver={documentAdapter ? undefined : versionWeaver}
                />
              </section>
            </div>
          ) : canvasView !== "designer" ? (
            <fieldset className="wf-snapshot-properties" disabled={editorDoc.pinned}>
              <VariableRenameContext.Provider value={documentAdapter ? null : { scopeId: workflowVariableScopeId, onVariableRenamed: variableRename.onVariableRenamed }}>
              <WorkflowDataView section={canvasView} draft={draft} context={context} onStateChange={updateDraftState} />
              </VariableRenameContext.Provider>
            </fieldset>
          ) : (
          <>
          <ScopeBreadcrumb frames={visibleFrames} onNavigate={next => navigateToScope(next, null)} />
          {draft.state.rootActivity ? <NativeBlockCommands
            toolbarHost={canvasToolsHost}
            endpoint={context}
            bpmnImportFile={frames.length === 0 ? bpmnImportFile : null}
            onBpmnImportFileConsumed={() => setBpmnImportFile(null)}
            context={{
              document: { rootActivity: draft.state.rootActivity, layout: draft.layout, activityPresentation: draft.activityPresentation ?? [], workflowVariables: draft.state.variables ?? [] },
              catalog, scope: frames, canEdit: editorDoc.canEdit() && canAddActivitiesToCanvas && !isUnsupportedDesigner && !editorDoc.pinned,
              referenceContext: [Object.fromEntries(Object.entries(draft.state).filter(([key]) => key !== "rootActivity"))],
              sourceKey: JSON.stringify([draft, persistedDraft, selectedCanvasNodeIds, documentAdapter?.weaverResource?.revision(), descriptorStatus]),
              expressionScopePreservation: composeExpressionScopePreservation(expressionEditors)
            }}
            selectedNodeIds={selectedCanvasNodeIds}
            createPosition={nextNativeBlockPosition(authoringNodes, selectedNodeId)}
            validate={async document => {
              if (!editorDoc.canEdit() || editorDoc.pinned || (!documentAdapter && !persistedDraft)) return { state: "unavailable", messages: ["Candidate validation is unavailable for this resource."] };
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
                  activities={paletteCatalog}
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
              onDelete={deleteCanvasNode}
              onDuplicate={nodeId => duplicateSelectedActivities([nodeId])}
              onSetWorkflowStart={setWorkflowStart}
              onAddCollectionItem={addCollectionSlotItem}
              onOpenSlot={(ownerId, label, slot) => enterSlotScope(ownerId, slot, slotCrumbLabel(label, slot))}
            >
              {connectMenu ? <ConnectMenu clientX={connectMenu.clientX} clientY={connectMenu.clientY} activities={paletteCatalog} onPick={onConnectMenuPick} onClose={() => setConnectMenu(null)} /> : null}
            </SequenceDesigner>
          ) : <GraphAuthoringCanvas
            canvasRef={canvasRef}
            nodeActions={nodeActions}
            nodeResize={isFlowchartDesigner && !editorDoc.pinned ? resizeNode : null}
            collectionAction={canAddActivitiesToCanvas ? addCollectionSlotItem : null}
            canvasProps={{
              tabIndex: -1,
              "aria-label": "Workflow canvas",
              onDragOver: onCanvasDragOver,
              onDragLeave: onCanvasDragLeave,
              onDrop: onCanvasDrop,
              onKeyDownCapture: event => activateWorkflowCanvasNode(event, nodeId => {
                closeActivityContextMenu();
                selectEditorNode(nodeId);
              })
            }}
            edgeActions={edgeActions}
            availabilityLookup={availabilityLookup}
            slotNavigation={slotNavigation}
            reactFlowProps={{
              nodes,
              edges,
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
              onPaneClick: () => {
                closeActivityContextMenu();
                select(null);
              },
              onPaneContextMenu: event => {
                event.preventDefault();
                closeActivityContextMenu();
              },
              onNodeClick: (_, node) => {
                closeActivityContextMenu();
                if (runCanvas.attached) selectEditorNode(node.id);
                else canvas.inspectSelectedNode(node.id);
              },
              onNodeContextMenu: isUnsupportedDesigner || editorDoc.pinned ? undefined : (event, node) => {
                event.preventDefault();
                const selectedIds = nodes.filter(candidate => candidate.selected).map(candidate => candidate.id);
                const nodeIds = selectedIds.includes(node.id) ? selectedIds : [node.id];
                if (!selectedIds.includes(node.id)) select(node.id);
                openActivityContextMenu(event.clientX, event.clientY, nodeIds);
              },
              onNodeDragStop: isUnsupportedDesigner || editorDoc.pinned ? undefined : commitLayout,
              nodesConnectable: canCreateActivityFromPort,
              nodesDraggable: !isUnsupportedDesigner && !editorDoc.pinned,
              deleteKeyCode: isUnsupportedDesigner || editorDoc.pinned ? null : ["Backspace", "Delete"]
            }}
            overlays={<>
            {insideEmptySlot ? (
              <SlotEmptyState
                slotLabel={scope?.slot.label ?? "this slot"}
                catalog={paletteCatalog}
                onPickActivity={pickActivityForEmptySlot}
                onBrowseAll={openEmptyConnectMenu}
              />
            ) : inlineSteps ? (
              <AddStepButton disabled={!canAddActivitiesToCanvas} onOpen={openAddStepMenu} />
            ) : (isFlowchartDesigner || isBpmnDesigner) && nodes.length === 0 ? (
              <button type="button" className="wf-empty-canvas-add" onClick={() => openEmptyConnectMenu()}>
                <Plus size={15} /> Add activity
              </button>
            ) : null}
            {connectMenu ? (
              <ConnectMenu
                clientX={connectMenu.clientX}
                clientY={connectMenu.clientY}
                activities={paletteCatalog}
                elements={connectMenu.kind === "fromEmpty" ? elements : emptyGraphElements}
                onPick={onConnectMenuPick}
                onPickElement={onConnectMenuPickElement}
                onClose={() => setConnectMenu(null)}
              />
            ) : null}
            {activityContextMenu ? (
              <ActivityCanvasContextMenu
                x={activityContextMenu.x}
                y={activityContextMenu.y}
                onDuplicate={() => duplicateSelectedActivities(activityContextMenu.nodeIds)}
                onClose={closeActivityContextMenu}
              />
            ) : null}
            </>}
          />}
          <div ref={publicationValidationRef} role="region" aria-label="Workflow validation" tabIndex={-1}>
          <ValidationPanel
            draft={draft}
            errors={combinedValidationErrors}
            onRepair={repairVariableReference}
            onSelectNode={goToValidationNode}
            onSetAsStartNode={isFlowchartScope ? setStartNode : undefined}
            activityLabels={activityLabels}
            unavailable={draftValidations.available === false || draftValidations.status === "error"}
            pending={localDraftValidation.pending || (!documentAdapter && draftValidations.available !== false && draftValidations.status !== "ready" && draftValidations.status !== "error")}
            expanded={validationPanelOpen}
            onExpandedChange={setValidationPanelOpen}
          />
          </div>
          </>
          )}
        </section>}
        inspector={{
          ariaLabel: "Inspector panel",
          tabLabel: "Inspector panel tabs",
          tabs: rightPanelTabs,
          keepMountedTabIds: runCanvas.attached ? ["inspector", "runtime"] : [],
          activeTabId: activeRightPanel.id,
          onSelect: setActiveRightPanelId
        }}
      />
      {/* Below the workbench: the notice arrives after a rename commits, and above it would move the tabs under a click. */}
      <VariableRenameNotice
        outcome={variableRename.outcome}
        labelFor={variableRenameLabel}
        onSelectReference={goToRenamedReference}
        onDismiss={dismissVariableRename}
      />
    </section>
  );
}
