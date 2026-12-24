import type { ActivityContractTypeCapability } from "./activityDefinitionTypes";
import { typeAllowsNull } from "./typeNullability";
import { workflowStateStorage } from "./activityContractAuthoring";
import { ExpressionEditorWithDataInsertion } from "./ExpressionEditorWithDataInsertion";
import { getActivityGraphOutputSetters } from "./activityGraphOutputSources";
import { nextNativeBlockPosition } from "./graph-authoring/nativeBlockPlacement";
import type { GraphAuthoringView } from "./graph-authoring/GraphAuthoringView";
import { presentationScopeFrames } from "./graph-authoring/presentationScopeFrames";
import { NativeBlockCommands } from "./graph-authoring/NativeBlockCommands";
import { useNativeBlockAuthority } from "./graph-authoring/nativeBlockAuthority";
import { composeExpressionScopePreservation } from "./graph-authoring/expressionScopePreservation";
import { composePromotionExpressionSupport } from "./graph-authoring/promotionExpressionSupport";
import { activityGraphPromotionPayload } from "./graph-authoring/blockPromotionHostDocuments";
import type { BlockPromotionHost } from "./graph-authoring/BlockPromotionDialog";
import type { NativeBlockDocument } from "./graph-authoring/nativeBlocks";
import { indexActivityPresentation, normalizeActivityPresentation, resolveActivityLabel, updateActivityPresentation } from "./activityPresentation";
import { activityPaletteNotice, getActivityPaletteContext, isActivityOfferedInContext } from "./graph-authoring/activityPaletteContext";
import { useCallback, useContext, useEffect, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import type { Edge, Node, XYPosition } from "@xyflow/react";
import { ArrowDown, ArrowLeft, ArrowRight, ArrowUp, Boxes, ListTree, Plus, Trash2 } from "lucide-react";
import type {
  StudioActivityDefinitionContract,
  StudioActivityDefinitionImplementationEditorProps,
  StudioActivityDiagnosticFocusResult,
  StudioActivityInputDescriptor,
  StudioExpressionDescriptor,
  StudioExpressionEditorContribution
} from "@elsa-workflows/studio-sdk";
import { useStudioThemeLayout } from "@elsa-workflows/studio-sdk";
import { StudioButton, StudioField } from "@elsa-workflows/studio-ui";
import type { ActivityCatalogItem, ActivityNode, ArgumentType, VariableDefinition, WorkflowDefinitionState, WorkflowDraft, WorkflowInput } from "./workflowTypes";
import {
  buildCanvas,
  collectActivityNodeIds,
  createActivityNode,
  findNodeScopePath,
  getActivityDisplay,
  getChildSlots,
  planSlotNavigation,
  replaceSlotActivities,
  resolveScope,
  resolveScopeFrames,
  syncCanvasToScope,
  slotCrumbLabel,
  updateActivity,
  withFlowchartConnections,
  type ChildSlot,
  type ScopeFrame,
  type WorkflowNodeData
} from "./workflowAdapter";
import { createNodeId } from "./workflow-editor/editorHelpers";
import { useActivityAuthoringCapabilities, useWorkflowActivities } from "./api/activityDesign";
import { activityGraphDiagnosticFocusEvent, type ActivityGraphDiagnosticFocusEventDetail } from "./activityGraphDiagnosticFocus";
import { ActivityPalettePanel } from "./workflow-editor/ActivityPalettePanel";
import { groupActivityPalette } from "./workflow-editor/editorHelpers";
import { GraphAuthoringCanvas } from "./graph-authoring/GraphAuthoringCanvas";
import { activityGraphDocumentAdapter, activityGraphLayoutToDesign } from "./activityGraphDocumentAdapter";
import type { WorkflowEdge, WorkflowEditorPanelTab } from "./workflow-editor/editorTypes";
import { GraphAuthoringWorkbench } from "./graph-authoring/GraphAuthoringWorkbench";
import { AddStepButton, authorsInline } from "./graph-authoring/AddStepButton";
import { useGraphAuthoringCanvas } from "./graph-authoring/useGraphAuthoringCanvas";
import { persistedNodeWidth } from "./graph-authoring/nodeWidth";
import {
  useGraphCanvasInteractions,
  type GraphCanvasCommitOptions,
  type GraphCanvasMode,
  type GraphCanvasPlacement,
  type GraphCanvasStamp
} from "./graph-authoring/useGraphCanvasInteractions";
import {
  buildBpmnCanvas,
  bindBpmnDecision,
  bpmnGatewayConversionBlocker,
  collectRemovedGraphNodeIds,
  createBpmnBoundNode,
  createBpmnFlowEdge,
  findBpmnElement,
  nextBpmnPlacementPosition,
  readBpmnElements,
  readBpmnSequenceFlows,
  syncBpmnCanvasToScope,
  updateBpmnDefaultFlow,
  updateBpmnElement,
  updateBpmnFlow,
  type BpmnNodeData
} from "./bpmn/bpmnAdapter";
import { BpmnElementInspector, BpmnElementConfiguration, BpmnElementNameField } from "./bpmn/BpmnElementInspector";
import { bpmnPaletteElements } from "./bpmn/bpmnPaletteElements";
import { emptyGraphElements } from "./graph-authoring/graphPaletteElements";
import { bpmnElementTypeLabel, isBpmnDecisionType, type BpmnElement, type BpmnSequenceFlow } from "./bpmn/bpmnTypes";
import { filterGraphAuthoringContributions } from "./graph-authoring/graphAuthoringContributions";
import { ScopedVariablesEditor } from "./WorkflowPropertiesView";
import { toActivityDescriptor } from "./workflow-editor/useWorkflowEditorData";
import { ScopeBreadcrumb } from "./workflow-editor/ScopeBreadcrumb";
import { applyActivityDuplicatePlan, planActivityDuplicate, snapshotSelectedActivities } from "./workflow-editor/duplicateActivities";
import { SlotEmptyState } from "./workflow-editor/SlotEmptyState";
import { ConnectMenu } from "./workflow-editor/graph";
import { listExpressionDescriptors } from "./api/expressions";
import { WorkflowReferenceAuthoringProvider } from "./workflowReferenceAuthoring";
import { ActivityDefinitionAuthoringTabsHostContext } from "./activityDefinitionAuthoringTabsHost";
import {
  activityGraphInspectorCollapsedStorageKey,
  activityGraphInspectorWidthStorageKey,
  activityGraphPaletteCollapsedStorageKey,
  activityGraphPaletteWidthStorageKey,
  activityGraphSidePanelMaximizedStorageKey
} from "./workflow-editor/constants";
import { getDialogs } from "./workflow-editor/dialogs";
import { useSidePanelLayout, type SidePanelLayoutStorageKeys } from "./workflow-editor/useSidePanelLayout";
import {
  InspectorPanel,
  type ActivityInspectorTabId
} from "./workflow-editor/InspectorPanel";
import { compareWorkflowPanelTabs } from "./workflow-editor/PanelTabList";
import { supportsScopedVariables, WORKFLOW_SCOPE_ID } from "./scopedVariables";
import { getActivityGraphOutcomeMappingOptions, type ActivityGraphOutcomeChoice } from "./activityGraphOutcomeMappingOptions";
import { SequenceDesigner } from "./graph-authoring/SequenceDesigner";
import { addCollectionItem, getCollectionSlots, type CollectionSlot } from "./collectionSlots";
import { WorkflowCanvasCommandBar, WorkflowCanvasToolsHostContext } from "./workflow-editor/WorkflowEditorToolbar";
export { getActivityGraphOutcomeMappingOptions } from "./activityGraphOutcomeMappingOptions";
export type { ActivityGraphOutcomeChoice } from "./activityGraphOutcomeMappingOptions";

export interface ActivityGraphOutcomeMapping {
  sourceOutcomeReferenceKey: string;
  boundaryOutcomeReferenceKey: string;
}

export interface ActivityGraphPayload {
  rootActivity: ActivityNode;
  variables: unknown[];
  outputMappings: ActivityGraphOutputMapping[];
  outcomeMappings: ActivityGraphOutcomeMapping[];
}

export interface ActivityGraphOutputMapping {
  outputReferenceKey: string;
  source: {
    syntax: string;
    value: unknown;
    [key: string]: unknown;
  };
  [key: string]: unknown;
}

const emptyActivities: ActivityNode[] = [];
const emptyOutcomeContracts: StudioActivityDefinitionContract["outcomes"] = [];
const activityGraphSidePanelStorageKeys: SidePanelLayoutStorageKeys = {
  paletteWidth: activityGraphPaletteWidthStorageKey,
  inspectorWidth: activityGraphInspectorWidthStorageKey,
  paletteCollapsed: activityGraphPaletteCollapsedStorageKey,
  inspectorCollapsed: activityGraphInspectorCollapsedStorageKey,
  maximized: activityGraphSidePanelMaximizedStorageKey
};

export function ActivityGraphPublicInterfaceEditor({
  draftId,
  contractSection,
  context,
  contract,
  providerSchemaVersion,
  value,
  expressionEditors = [],
  readOnly,
  onChange
}: StudioActivityDefinitionImplementationEditorProps) {
  const catalogQuery = useWorkflowActivities(context);
  const publicTypeCapabilities = useActivityAuthoringCapabilities(context);
  const catalog = useMemo(() => catalogQuery.data?.activities ?? [], [catalogQuery.data?.activities]);
  const catalogByVersion = useMemo(() => new Map(catalog.map(item => [item.activityVersionId, item])), [catalog]);
  const payload = normalizePayload(value.payload);
  const root = payload.rootActivity;
  const assignedOutputNames = activityGraphAssignedOutputNames(activityGraphDocumentAdapter.readRoot(value), catalogByVersion);
  const outcomeMappingOptions = useMemo(
    () => getActivityGraphOutcomeMappingOptions(
      root,
      catalogByVersion.get(root.activityVersionId),
      { outcomes: contract?.outcomes ?? emptyOutcomeContracts }
    ),
    [catalogByVersion, contract, root]
  );
  const [sourceOutcomeReferenceKey, setSourceOutcomeReferenceKey] = useState("");
  const [boundaryOutcomeReferenceKey, setBoundaryOutcomeReferenceKey] = useState("");
  const expressionState = useActivityGraphExpressionDescriptors(context);
  const publicInputs = useMemo(
    () => (contract?.inputs ?? []).map(input => toWorkflowInput(input, publicTypeCapabilities.data?.types ?? [])),
    [contract?.inputs, publicTypeCapabilities.data?.types]
  );
  const visibleVariables = useMemo(
    () => payload.variables.flatMap(toVisibleGraphVariable),
    [payload.variables]
  );
  // The root lets pickers offer the variables of containers inside the body, as the workflow editor does.
  const workflowState = useMemo<WorkflowDefinitionState>(
    () => ({ inputs: publicInputs, outputs: contract?.outputs ?? [], variables: toWorkflowVariables(payload.variables), rootActivity: root }),
    [contract?.outputs, payload.variables, publicInputs, root]
  );

  useEffect(() => {
    setSourceOutcomeReferenceKey(current => outcomeMappingOptions.sourceOutcomes.some(outcome => outcome.referenceKey === current) ? current : "");
    setBoundaryOutcomeReferenceKey(current => outcomeMappingOptions.boundaryOutcomes.some(outcome => outcome.referenceKey === current) ? current : "");
  }, [outcomeMappingOptions]);

  const commitPayload = (nextPayload: ActivityGraphPayload) => {
    onChange({ ...value, payload: { ...(isRecord(value.payload) ? value.payload : {}), ...nextPayload } });
  };
  const updateOutcomeMappings = (outcomeMappings: ActivityGraphOutcomeMapping[]) => {
    commitPayload({ ...payload, outcomeMappings });
  };
  const addOutcomeMapping = () => {
    if (!sourceOutcomeReferenceKey || !boundaryOutcomeReferenceKey) return;
    if (!canAddActivityGraphOutcomeMapping(payload.outcomeMappings, sourceOutcomeReferenceKey)) return;
    updateOutcomeMappings([
      ...payload.outcomeMappings,
      { sourceOutcomeReferenceKey, boundaryOutcomeReferenceKey }
    ]);
    setSourceOutcomeReferenceKey("");
    setBoundaryOutcomeReferenceKey("");
  };
  const updateOutputMapping = (
    outputReferenceKey: string,
    source: ActivityGraphOutputMapping["source"] | null
  ) => {
    const retained = payload.outputMappings.filter(mapping => mapping.outputReferenceKey !== outputReferenceKey);
    commitPayload({
      ...payload,
      outputMappings: source ? [...retained, { outputReferenceKey, source }] : retained
    });
  };
  const mappedOutcomeTargets = new Set(payload.outcomeMappings.map(mapping => mapping.boundaryOutcomeReferenceKey));
  const unresolvedOutcomes = outcomeMappingOptions.boundaryOutcomes.filter(outcome => !mappedOutcomeTargets.has(outcome.referenceKey));

  return (
    <div className={`ad-graph-public-interface wf-tokens${contractSection ? " is-section-focused" : ""}`}>
      <header className="ad-interface-connections-header"><h2>Designer connections</h2><p>Connect designer results to the public interface.</p></header>
      {(!contractSection || contractSection === "outputs") && <section className="ad-graph-output-mappings" aria-labelledby="activity-graph-output-mappings-title">
        <h3 id="activity-graph-output-mappings-title">Output values</h3>
        {(contract?.outputs ?? []).length > 0 ? <p>Assign outputs in the designer with Set Output, or choose a value here.</p> : null}
        {(contract?.outputs ?? []).length === 0
          ? <p className="wf-muted">Add an output above to connect a value.</p>
          : <WorkflowReferenceAuthoringProvider
              inputBindingTarget="referenceKey"
              workflowState={workflowState}
              workflowInputs={publicInputs}
              visibleVariables={visibleVariables}
              status="ready"
            >
              {(contract?.outputs ?? []).map(output => {
                const mapping = payload.outputMappings.find(item => item.outputReferenceKey === output.referenceKey);
                return (
                  <ActivityGraphOutputMappingEditor
                    key={output.referenceKey}
                    draftId={draftId}
                    output={output}
                    mapping={mapping}
                    assignedBySetOutput={assignedOutputNames.has(output.name)}
                    expressionDescriptors={expressionState.descriptors}
                    expressionDescriptorStatus={expressionState.status}
                    expressionEditors={expressionEditors}
                    root={root}
                    readOnly={readOnly}
                    onChange={source => updateOutputMapping(output.referenceKey, source)}
                  />
                );
              })}
            </WorkflowReferenceAuthoringProvider>}
      </section>}

      {(!contractSection || contractSection === "outcomes") && (providerSchemaVersion === "2" ? <section className="ad-graph-outcome-mappings" aria-labelledby="activity-graph-outcome-mappings-title">
        <h3 id="activity-graph-outcome-mappings-title">Completion paths</h3>
        <p>Choose an activity outcome for each designer path. Several paths can share an outcome.</p>
        {payload.outcomeMappings.length ? <ul>{payload.outcomeMappings.map(mapping => <li key={mapping.sourceOutcomeReferenceKey}>
          <span>{outcomeName(outcomeMappingOptions.sourceOutcomes, mapping.sourceOutcomeReferenceKey)} → {outcomeName(outcomeMappingOptions.boundaryOutcomes, mapping.boundaryOutcomeReferenceKey)}</span>
          <StudioButton variant="ghost" size="sm" onClick={() => updateOutcomeMappings(payload.outcomeMappings.filter(item => item !== mapping))} disabled={readOnly}>Remove connection</StudioButton>
        </li>)}</ul> : <p>No completion paths connected yet.</p>}
        {unresolvedOutcomes.length > 0 ? <p role="alert">Outcomes still needing a connection: {unresolvedOutcomes.map(item => item.name).join(", ")}.</p> : null}
        {outcomeMappingOptions.sourceOutcomes.length === 0 ? <p role="status">This designer does not expose any connectable completion paths.</p> : outcomeMappingOptions.boundaryOutcomes.length === 0 ? <p role="status">Add an enabled outcome above before connecting a completion path.</p> : <div className="ad-graph-outcome-mapping-add">
          <StudioField label={<><span>When the designer finishes with</span></>}><select aria-label="Designer outcome" value={sourceOutcomeReferenceKey} onChange={event => setSourceOutcomeReferenceKey(event.target.value)} disabled={readOnly}><option value="">Select an outcome</option>{outcomeMappingOptions.sourceOutcomes.map(outcome => <option key={outcome.referenceKey} value={outcome.referenceKey} disabled={payload.outcomeMappings.some(mapping => mapping.sourceOutcomeReferenceKey === outcome.referenceKey)}>{outcome.name}</option>)}</select></StudioField>
          <StudioField label={<><span>Return this activity outcome</span></>}><select aria-label="Activity outcome" value={boundaryOutcomeReferenceKey} onChange={event => setBoundaryOutcomeReferenceKey(event.target.value)} disabled={readOnly}><option value="">Select an emitted outcome</option>{outcomeMappingOptions.boundaryOutcomes.map(outcome => <option key={outcome.referenceKey} value={outcome.referenceKey}>{outcome.name}</option>)}</select></StudioField>
          <StudioButton size="sm" onClick={addOutcomeMapping} disabled={readOnly || !sourceOutcomeReferenceKey || !boundaryOutcomeReferenceKey}>Connect</StudioButton>
        </div>}
      </section> : <section className="ad-inline-status" role="status">
        <details><summary>Compatibility details</summary>Schema 1 retains its historical single <code>done</code> boundary. Migrate explicitly to schema 2 to author outcome mappings.</details>
      </section>)}
    </div>
  );
}

export function ActivityGraphVariablesEditor({ context, value, readOnly, onChange }: Pick<StudioActivityDefinitionImplementationEditorProps, "context" | "value" | "readOnly" | "onChange">) {
  const payload = normalizePayload(value.payload);
  return <fieldset disabled={readOnly} className="wf-container-variables wf-tokens ad-definition-variables-editor">
    <ScopedVariablesEditor
      context={context}
      variables={toVariableEditorRecords(payload.variables)}
      title="Variables"
      addLabel="Add variable"
      emptyLabel="No variables defined for this activity."
      onChange={next => onChange({ ...value, payload: {
        ...(isRecord(value.payload) ? value.payload : {}),
        variables: fromVariableEditorRecords(next)
      } })}
    />
  </fieldset>;
}

export function ActivityGraphImplementationEditor({
  context,
  definitionId,
  draftId,
  contract,
  value,
  propertyEditors = [],
  expressionEditors = [],
  graphAuthoringPanels = [],
  historyResetKey = `${draftId}:active`,
  readOnly,
  onChange
}: StudioActivityDefinitionImplementationEditorProps) {
  const blockAuthority = useNativeBlockAuthority();
  const promotionCapabilities = useActivityAuthoringCapabilities(context);
  const promotionExpressionSupport = useMemo(() => composePromotionExpressionSupport(expressionEditors), [expressionEditors]);
  const catalogQuery = useWorkflowActivities(context);
  const catalog = useMemo(() => catalogQuery.data?.activities ?? [], [catalogQuery.data?.activities]);
  const catalogByVersion = useMemo(() => new Map(catalog.map(item => [item.activityVersionId, item])), [catalog]);
  const [scopePath, setScopePath] = useState<ScopeFrame[]>([]);
  const [selectedNodeId, setSelectedNodeId] = useState<string | null>(null);
  const [paletteSearch, setPaletteSearch] = useState("");
  const [activeLeftPanelId, setActiveLeftPanelId] = useState("activities");
  const themeLayout = useStudioThemeLayout();
  const [activeRightPanelId, setActiveRightPanelId] = useState("inspector");
  const [activeInspectorTabId, setActiveInspectorTabId] = useState<ActivityInspectorTabId>("inputs");
  const [diagnosticFocusVersion, setDiagnosticFocusVersion] = useState(0);
  const [nativeBlockToolsHost, setNativeBlockToolsHost] = useState<HTMLElement | null>(null);
  const canvasToolbarHost = useContext(WorkflowCanvasToolsHostContext);
  const authoringTabsHostRef = useContext(ActivityDefinitionAuthoringTabsHostContext);
  const designerViewIsActive = !authoringTabsHostRef || authoringTabsHostRef.activeView === "designer";
  const editorRef = useRef<HTMLDivElement | null>(null);
  const pendingDiagnosticFocusRef = useRef<{
    target: "root" | string;
    complete(result: StudioActivityDiagnosticFocusResult): void;
  } | null>(null);
  const confirmationContextRef = useRef({ value, scopePath, selectedNodeId, readOnly });
  confirmationContextRef.current = { value, scopePath, selectedNodeId, readOnly };
  const expressionState = useActivityGraphExpressionDescriptors(context);
  const sidePanelLayout = useSidePanelLayout(activityGraphSidePanelStorageKeys, { palettePresent: true });
  const { setInspectorCollapsed } = sidePanelLayout;

  const historyView = useRef<GraphAuthoringView>({ frames: [], selectedNodeIds: [], primaryNodeId: null });
  const pendingHistoryView = useRef<GraphAuthoringView | null>(null);

  const buildModel = useCallback((documentRoot: ActivityNode, layout: ReturnType<typeof activityGraphLayoutToDesign>, document: typeof value) => {
    const documentScope = resolveScope(documentRoot, resolveScopeFrames(documentRoot, scopePath, catalogByVersion), catalogByVersion);
    if (!documentScope) return { nodes: [], edges: [] };
    const { owner: documentOwner, slot: documentSlot } = documentScope;
    const documentOwnerItem = catalogByVersion.get(documentOwner.activityVersionId);
    if (!supportsActivityNode(documentOwner, documentOwnerItem)) return { nodes: [], edges: [] };
    // A BPMN scope's canvas nodes are its process ELEMENTS (an activity-bearing element carries its
    // child through `childNodeId`), not the slot activities — see the bpmn adapter.
    const model = documentSlot.mode === "bpmn"
      ? buildBpmnCanvas({ owner: documentOwner, slot: documentSlot }, catalog, layout, document.activityPresentation) as unknown as {
          nodes: Node<WorkflowNodeData>[];
          edges: Edge[];
        }
      : buildCanvas({ owner: documentOwner, slot: documentSlot }, catalog, layout, undefined, document.activityPresentation);
    return { nodes: model.nodes.map(node => {
      const activity = documentSlot.activities.find(candidate => candidate.nodeId === (node.data.runtimeNodeId ?? node.id));
      return activity ? { ...node, data: { ...node.data, collectionSlots: getCollectionSlots(activity, catalogByVersion.get(activity.activityVersionId)) } } : node;
    }), edges: model.edges as WorkflowEdge[] };
  }, [catalog, catalogByVersion, scopePath]);

  const applyModel = useCallback((
    document: typeof value,
    nextNodes: Node<WorkflowNodeData>[],
    nextEdges: WorkflowEdge[],
    options?: GraphCanvasCommitOptions
  ) => {
    const documentRoot = activityGraphDocumentAdapter.readRoot(document);
    const documentScope = resolveScope(documentRoot, resolveScopeFrames(documentRoot, scopePath, catalogByVersion), catalogByVersion);
    if (!documentScope) return document;
    const { owner: documentOwner, slot: documentSlot } = documentScope;
    const documentOwnerItem = catalogByVersion.get(documentOwner.activityVersionId);
    if (!supportsActivityNode(documentOwner, documentOwnerItem)) return document;
    // Activities the shared canvas layer created in place (edge splice, connect menu) are not in the
    // slot yet; without them the sync would drop the node it just placed.
    const createdActivities = options?.createdActivities ?? [];
    const canvasScope = { owner: documentOwner, slot: documentSlot };
    let nextOwner: ActivityNode;
    if (documentSlot.mode === "bpmn") {
      // Writes the elements and sequence flows as well as the slot activities; syncCanvasToScope would
      // persist the activities alone and leave the process structure without matching elements.
      nextOwner = syncBpmnCanvasToScope(
        canvasScope,
        nextNodes as unknown as Node<BpmnNodeData>[],
        nextEdges,
        createdActivities
      );
    } else {
      nextOwner = syncCanvasToScope(canvasScope, nextNodes, nextEdges, createdActivities);
      if (documentSlot.mode === "flowchart") nextOwner = withFlowchartConnections(nextOwner, nextEdges);
    }
    const nextRoot = updateActivity(documentRoot, documentOwner.nodeId, () => nextOwner, catalogByVersion);
    const existingLayout = activityGraphDocumentAdapter.readLayout(document);
    const removedNodeIds = new Set(options?.removedNodeIds ?? []);
    const nextLayout = documentSlot.mode === "sequence"
      ? existingLayout.filter(record => !removedNodeIds.has(record.nodeId))
      : mergeCanvasLayout(existingLayout, nextNodes, options?.removedNodeIds);
    return activityGraphDocumentAdapter.replaceGraph(document, nextRoot, nextLayout);
  }, [catalogByVersion, scopePath]);

  const reconcileDocument = useCallback((previous: typeof value, next: typeof value) => {
    const previousIds = collectActivityNodeIds(activityGraphDocumentAdapter.readRoot(previous), catalogByVersion);
    const nextIds = collectActivityNodeIds(activityGraphDocumentAdapter.readRoot(next), catalogByVersion);
    const removed = new Set([...previousIds].filter(id => !nextIds.has(id)));
    if (!next.activityPresentation) return next;
    return {
      ...next,
      activityPresentation: next.activityPresentation.filter(record => !removed.has(record.nodeId))
    };
  }, [catalogByVersion]);

  const canvas = useGraphAuthoringCanvas({
    document: value,
    adapter: activityGraphDocumentAdapter,
    resetKey: historyResetKey,
    selectedNodeId,
    buildModel,
    applyModel,
    reconcileDocument,
    documentSignature: activityGraphDocumentSignature,
    captureView: () => structuredClone(historyView.current),
    restoreView(view, document) {
      const documentRoot = activityGraphDocumentAdapter.readRoot(document);
      const path = resolveScopeFrames(documentRoot, view.frames, catalogByVersion);
      const restoredScope = resolveScope(documentRoot, path, catalogByVersion);
      const visible = restoredScope?.slot.mode === "bpmn"
        ? readBpmnElements(restoredScope.owner).map(element => element.elementId)
        : restoredScope?.slot.activities.map(node => node.nodeId) ?? [];
      const ids = view.selectedNodeIds.filter(id => visible.includes(id));
      const primary = view.primaryNodeId && ids.includes(view.primaryNodeId) ? view.primaryNodeId : ids.at(-1) ?? null;
      pendingHistoryView.current = { frames: path, selectedNodeIds: ids, primaryNodeId: primary };
      setScopePath(path);
      setSelectedNodeId(primary);
    },
    onChange
  });
  const { nodes, edges, setNodes, setEdges, commitCanvas, commitDocument, undo, redo, canUndo, canRedo } = canvas;
  const payload = normalizePayload(value.payload);
  // Promotion may rewrite graph-owned mappings outside the root (output mappings reading block results). The
  // public contract belongs to the definition editor, so a proposal that would change it is refused here.
  const promotionDocument = (document: NativeBlockDocument, referenceContext: unknown[]) => {
    const replaced = activityGraphDocumentAdapter.replaceGraph(value, document.rootActivity, document.layout);
    const promoted = activityGraphPromotionPayload(contract, (value.payload ?? {}) as Record<string, unknown>, normalizePayload(replaced.payload).rootActivity, referenceContext);
    return promoted ? { ...replaced, payload: promoted, activityPresentation: document.activityPresentation } : null;
  };
  const blockPromotion: BlockPromotionHost = {
    resourceKind: "activity-definition-graph",
    publicInputs: (contract?.inputs ?? []).filter(input => input.type).map(input => ({ referenceKey: input.referenceKey, name: input.name,
      type: input.type as unknown as ArgumentType, isRequired: input.isRequired === true, default: input.default })),
    capabilities: promotionCapabilities.data ?? null,
    capabilitiesState: promotionCapabilities.isPending ? "loading" : promotionCapabilities.isError ? "failed" : "ready",
    expressionBoundary: promotionExpressionSupport,
    refreshCatalog: async () => {
      const result = await catalogQuery.refetch();
      if (result.isError) throw new Error("Studio could not reload the activity catalog. Try again when the service is available.");
    },
    validate: async (document, referenceContext) => {
      const candidate = promotionDocument(document, referenceContext);
      if (!candidate) return { state: "invalid", messages: ["This promotion would change this activity's own public contract. Change the contract first, then promote again."] };
      return blockAuthority ? blockAuthority.validate(candidate) : { state: "unavailable", messages: [] };
    },
    apply: (document, referenceContext, selection, isCurrent) => {
      const candidate = promotionDocument(document, referenceContext);
      if (!candidate) throw new Error("This promotion would change this activity's own public contract.");
      if (!isCurrent() || readOnly || !blockAuthority?.canApply()) throw new Error("The resource changed before commit.");
      commitDocument(candidate);
      interactions.selectNodes(selection);
    },
    focusReplacement: nodeId => interactions.queueCanvasNodeFocus(nodeId)
  };
  const root = activityGraphDocumentAdapter.readRoot(value);
  const scopeFrames = resolveScopeFrames(root, scopePath, catalogByVersion);
  const scope = resolveScope(root, scopeFrames, catalogByVersion);
  const owner = scope?.owner ?? root;
  const ownerCatalogItem = catalogByVersion.get(owner.activityVersionId);
  const ownerSupported = supportsActivityNode(owner, ownerCatalogItem);
  const slot = ownerSupported ? scope?.slot : undefined;
  const isBpmnSlot = slot?.mode === "bpmn";
  const elements = isBpmnSlot ? bpmnPaletteElements : emptyGraphElements;
  // Authoring inline drops the activity list, not the Activities tab: it also holds the scope owner and
  // the root-composition chooser.
  const inlineSteps = authorsInline(themeLayout, isBpmnSlot);
  const activities = slot?.activities ?? emptyActivities;
  // A BPMN canvas selects ELEMENTS, whose id is the elementId rather than an activity node id. An
  // activity-bearing element resolves to the activity it binds so the ordinary inspector applies; a
  // pure structure element (event/gateway) binds nothing and leaves the scope owner inspected.
  const selectedActivityNodeId = isBpmnSlot
    ? (nodes.find(node => node.id === selectedNodeId)?.data as unknown as BpmnNodeData | undefined)?.boundActivity?.nodeId ?? null
    : selectedNodeId;
  const selected = activities.find(activity => activity.nodeId === selectedActivityNodeId) ?? null;
  const selectedCatalogItem = selected ? catalogByVersion.get(selected.activityVersionId) : undefined;
  const selectedIndex = selected ? activities.findIndex(activity => activity.nodeId === selected.nodeId) : -1;
  const selectedSupported = selected ? supportsActivityNode(selected, selectedCatalogItem) : true;
  const supportedActivities = catalog.filter(item => item.available !== false && supportsActivityGraphAuthoring(item));
  const paletteContext = getActivityPaletteContext("activity-definition-graph", root, owner.nodeId, slot, catalogByVersion);
  const isOfferedActivity = (activity: ActivityCatalogItem) => isActivityOfferedInContext(activity, paletteContext);
  const availableActivities = supportedActivities.filter(isOfferedActivity);
  const choicesForSlot = (owner: ActivityNode, slot: ChildSlot) => supportedActivities.filter(activity => isActivityOfferedInContext(activity,
    getActivityPaletteContext("activity-definition-graph", root, owner.nodeId, slot, catalogByVersion)));
  const paletteGroups = useMemo(() => groupActivityPalette(availableActivities), [availableActivities]);
  const paletteCategoryNames = useMemo(() => [...new Set([
    ...paletteGroups.map(group => group.category),
    ...elements.map(element => element.category)
  ])], [elements, paletteGroups]);
  const [expandedCategories, setExpandedCategories] = useState<Set<string>>(() => new Set(paletteCategoryNames));
  const filteredPaletteGroups = useMemo(() => {
    const search = paletteSearch.trim().toLocaleLowerCase();
    if (!search) return paletteGroups;
    return groupActivityPalette(availableActivities.filter(activity =>
      getActivityDisplay(activity).toLocaleLowerCase().includes(search) ||
      activity.activityTypeKey.toLocaleLowerCase().includes(search) ||
      activity.category.toLocaleLowerCase().includes(search)));
  }, [availableActivities, paletteGroups, paletteSearch]);
  useEffect(() => {
    setExpandedCategories(current => {
      let changed = false;
      const next = new Set(current);
      for (const category of paletteCategoryNames) {
        if (!next.has(category)) {
          next.add(category);
          changed = true;
        }
      }
      return changed ? next : current;
    });
  }, [paletteCategoryNames]);
  const supportedPanels = filterGraphAuthoringContributions(graphAuthoringPanels, "activity-definition-graph");
  const panelContext = {
    resourceKind: "activity-definition-graph" as const,
    context,
    definitionId,
    draftId,
    rootActivity: root,
    selectedActivity: selected,
    readOnly
  };
  const publicInputs = useMemo(
    () => (contract?.inputs ?? []).map(input => toWorkflowInput(input, promotionCapabilities.data?.types ?? [])),
    [contract?.inputs, promotionCapabilities.data?.types]
  );
  // The root lets pickers offer the variables of containers inside the body, as the workflow editor does.
  const workflowState = useMemo<WorkflowDefinitionState>(
    () => ({ inputs: publicInputs, outputs: contract?.outputs ?? [], variables: toWorkflowVariables(payload.variables), rootActivity: root }),
    [contract?.outputs, payload.variables, publicInputs, root]
  );
  const visibleVariables = useMemo(
    () => payload.variables.flatMap(toVisibleGraphVariable),
    [payload.variables]
  );
  const commitRoot = useCallback((nextRoot: ActivityNode, pinned?: PinnedGraphNodePosition) => {
    const currentLayout = activityGraphDocumentAdapter.readLayout(value);
    const reconciledLayout = reconcileGraphLayout(nextRoot, catalogByVersion, currentLayout, pinned);
    const currentScope = resolveScope(nextRoot, resolveScopeFrames(nextRoot, scopePath, catalogByVersion), catalogByVersion);
    const nextLayout = currentScope?.slot.mode === "sequence"
      ? reconciledLayout.filter(record => currentLayout.some(current => current.nodeId === record.nodeId))
      : reconciledLayout;
    commitDocument(activityGraphDocumentAdapter.replaceGraph(
      value,
      nextRoot,
      nextLayout
    ));
  }, [catalogByVersion, commitDocument, scopePath, value]);

  const updateOwnerActivities = useCallback((nextActivities: ActivityNode[], pinned?: PinnedGraphNodePosition) => {
    if (!slot) return;
    commitRoot(
      updateActivity(root, owner.nodeId, current => replaceSlotActivities(current, slot, nextActivities), catalogByVersion),
      pinned
    );
  }, [catalogByVersion, commitRoot, owner.nodeId, root, slot]);

  // Canvas node + ActivityNode pair for an activity placed in a BPMN scope: the element becomes the
  // canvas node (its id is the elementId) and binds the activity through `childNodeId`.
  const createPlacement = useCallback((activity: ActivityCatalogItem, position: XYPosition): GraphCanvasPlacement | null => {
    if (!isBpmnSlot) return null;
    const activityNode = createActivityNode(activity, createNodeId(activity));
    return {
      activityNode,
      node: createBpmnBoundNode(activity, activityNode, position) as unknown as Node<WorkflowNodeData>
    };
  }, [isBpmnSlot]);

  // The canvas stamp belongs to the shared interaction layer, which is constructed below (it consumes
  // `placeActivity`). A ref breaks that cycle for the BPMN placement path.
  const stampCanvasNodeRef = useRef<GraphCanvasStamp>(() => {});

  // BPMN placements cannot append to the slot the way the other modes do: the canvas is rendered from
  // the process elements, so an activity without a bound element has no representation and is dropped
  // by the next syncBpmnCanvasToScope. Stamp the element onto the canvas and commit that instead.
  const placeBpmnActivity = useCallback((activity: ActivityCatalogItem, position?: XYPosition) => {
    const placement = createPlacement(activity, position ?? nextBpmnPlacementPosition(nodes.length));
    if (!placement) return null;
    stampCanvasNodeRef.current(placement.node, { createdActivities: [placement.activityNode] });
    return placement.activityNode;
  }, [createPlacement, nodes.length]);

  const enterChildSlot = useCallback((ownerNodeId: string, childSlot: ChildSlot, label: string) => {
    const plan = planSlotNavigation(scopeFrames, owner, ownerNodeId, childSlot, label, catalogByVersion);
    if (!plan) return;
    setScopePath(plan.frames);
    setSelectedNodeId(plan.selectedNodeId);
  }, [catalogByVersion, owner, scopeFrames]);

  // The Activity Definition graph's answer to the workflow editor's drop routing: a graph with no root
  // yet adopts the first composition dropped on it, otherwise the activity appends to the open slot at
  // the cursor position.
  const placeActivity = useCallback((activity: ActivityCatalogItem, position?: XYPosition) => {
    if (readOnly) return null;
    if (!root.activityVersionId) {
      if (getChildSlots(createActivityNode(activity, "root"), activity).length === 0) return null;
      const nextRoot = createActivityNode(activity, root.nodeId || "root");
      setScopePath([]);
      setSelectedNodeId(null);
      commitDocument(replaceGraphRootAndClearOutcomes(value, nextRoot));
      return null;
    }
    if (!slot) return null;
    if (isBpmnSlot) return placeBpmnActivity(activity, position);
    const next = createActivityNode(activity, createNodeId(activity));
    updateOwnerActivities(
      [...activities, next],
      position ? { nodeId: next.nodeId, x: position.x, y: position.y } : undefined
    );
    if (slot.cardinality === "single" && activities.length === 0) {
      enterChildSlot(owner.nodeId, { ...slot, activities: [next] }, slotCrumbLabel(nodeLabel(owner, catalogByVersion), slot));
    } else {
      setSelectedNodeId(next.nodeId);
    }
    return next;
  }, [activities, catalogByVersion, commitDocument, enterChildSlot, isBpmnSlot, owner, placeBpmnActivity, readOnly, root.activityVersionId, root.nodeId, slot, updateOwnerActivities, value]);

  // BPMN canvas nodes are elements, so a delete must expand to the activity the element binds, that
  // activity's nested activities, and the element ids of any BPMN scope inside it.
  const resolveRemovedActivityNodeIds = useCallback((deleted: Node<WorkflowNodeData>[]) =>
    collectRemovedGraphNodeIds(deleted as unknown as Node<BpmnNodeData>[], activities, catalogByVersion),
    [activities, catalogByVersion]);

  const interactions = useGraphCanvasInteractions({
    nodes,
    edges,
    setNodes,
    setEdges,
    mode: toGraphCanvasMode(slot),
    scopeKey: `${definitionId}:${owner.nodeId}:${owner.activityVersionId}:${scopePath.map(frame => `${frame.ownerNodeId}:${frame.slotId}`).join("/")}`,
    canAddActivities: !readOnly,
    selectedNodeId,
    catalogByVersion,
    select: setSelectedNodeId,
    commitCanvas,
    isOfferedActivity,
    elements,
    placeActivity,
    createPlacement: isBpmnSlot ? createPlacement : undefined,
    createEdge: isBpmnSlot
      ? (source, target) => createBpmnFlowEdge(source, target) as WorkflowEdge
      : undefined,
    resolveRemovedActivityNodeIds
  });
  historyView.current = { frames: scopeFrames, selectedNodeIds: nodes.filter(node => node.selected).map(node => node.id), primaryNodeId: selectedNodeId };
  useEffect(() => {
    const pending = pendingHistoryView.current;
    if (!pending || JSON.stringify(pending.frames.map(frame => [frame.ownerNodeId, frame.slotId])) !== JSON.stringify(scopeFrames.map(frame => [frame.ownerNodeId, frame.slotId]))) return;
    if (pending.selectedNodeIds.some(id => !nodes.some(node => node.id === id))) return;
    pendingHistoryView.current = null;
    interactions.selectNodes(pending.selectedNodeIds, pending.primaryNodeId);
    if (pending.primaryNodeId) interactions.queueCanvasNodeFocus(pending.primaryNodeId);
  }, [interactions, nodes, scopeFrames]);

  const { stampCanvasNode } = interactions;
  stampCanvasNodeRef.current = stampCanvasNode;

  // Structure edits (element name, sequence-flow condition, default flow) rewrite the scope owner's BPMN
  // payload directly rather than going through the canvas mirror, the same way an inspector edit to an
  // activity does. commitRoot reconciles layout, which keys BPMN scopes by element id.
  const updateScopeOwnerBpmnPayload = useCallback((apply: (owner: ActivityNode) => ActivityNode) => {
    commitRoot(updateActivity(root, owner.nodeId, apply, catalogByVersion));
  }, [catalogByVersion, commitRoot, owner.nodeId, root]);

  const changeBpmnElement = useCallback((elementId: string, patch: Partial<BpmnElement>) =>
    updateScopeOwnerBpmnPayload(current => updateBpmnElement(current, elementId, patch)), [updateScopeOwnerBpmnPayload]);

  const changeBpmnFlow = useCallback((flowId: string, patch: Partial<BpmnSequenceFlow>) =>
    updateScopeOwnerBpmnPayload(current => updateBpmnFlow(current, flowId, patch)), [updateScopeOwnerBpmnPayload]);

  const setBpmnDefaultFlow = useCallback((sourceElementId: string, flowId: string | null) =>
    updateScopeOwnerBpmnPayload(current => updateBpmnDefaultFlow(current, sourceElementId, flowId)), [updateScopeOwnerBpmnPayload]);

  // A structure element has no underlying activity, so the ordinary activity inspector does not apply.
  // Activity-bearing elements keep routing to it through `selected` (their bound child).
  const selectedBpmnElement = isBpmnSlot ? findBpmnElement(owner, selectedNodeId) : null;
  const selectedBpmnElementFlows = useMemo(
    () => selectedBpmnElement
      ? readBpmnSequenceFlows(owner).filter(flow => flow.sourceRef === selectedBpmnElement.elementId)
      : [],
    [owner, selectedBpmnElement]
  );
  const bpmnFlowTargetLabel = useCallback((flow: BpmnSequenceFlow) => {
    const target = findBpmnElement(owner, flow.targetRef);
    return target ? target.name?.trim() || bpmnElementTypeLabel(target) : flow.targetRef;
  }, [owner]);
  const decisionCatalogItem = availableActivities.find(item => isBpmnDecisionType(item.activityTypeKey));
  const addBpmnDecision = () => {
    if (readOnly || !selectedBpmnElement || !decisionCatalogItem) return;
    const decision = createActivityNode(decisionCatalogItem, createNodeId(decisionCatalogItem));
    updateScopeOwnerBpmnPayload(current => bindBpmnDecision(current, selectedBpmnElement.elementId, decision));
  };
  const bpmnInspectorProps = selectedBpmnElement ? {
    element: selectedBpmnElement,
    outboundFlows: selectedBpmnElementFlows,
    onChangeElement: changeBpmnElement,
    onChangeFlow: changeBpmnFlow,
    onSetDefaultFlow: setBpmnDefaultFlow,
    targetLabelFor: bpmnFlowTargetLabel,
    readOnly,
    isDecision: isBpmnDecisionType(selected ? catalogByVersion.get(selected.activityVersionId)?.activityTypeKey : undefined),
    conversionBlockedReason: bpmnGatewayConversionBlocker(owner, selectedBpmnElement),
    onAddDecision: decisionCatalogItem ? addBpmnDecision : undefined
  } : null;

  // The provider-owned diagnostic focus seam addresses canvas nodes by document node id, which React
  // Flow does not put on the DOM.
  const accessibleNodes = useMemo(() => interactions.accessibleNodes.map(node => ({
    ...node,
    domAttributes: { ...node.domAttributes, "data-graph-node-id": node.id }
  })), [interactions.accessibleNodes]);

  useEffect(() => {
    if (!selectedNodeId) return;
    // BPMN selects elements by elementId, every other mode selects activities by node id.
    const present = isBpmnSlot
      ? nodes.some(node => node.id === selectedNodeId)
      : activities.some(activity => activity.nodeId === selectedNodeId);
    if (present || pendingDiagnosticFocusRef.current?.target === selectedNodeId) return;
    setSelectedNodeId(null);
  }, [activities, isBpmnSlot, nodes, selectedNodeId]);

  useEffect(() => {
    const editor = editorRef.current;
    if (!editor) return;
    const focusDiagnostic = (rawEvent: Event) => {
      const event = rawEvent as CustomEvent<ActivityGraphDiagnosticFocusEventDetail>;
      const location = event.detail.location;
      if (location.jsonPointer?.startsWith("/contract") || location.jsonPointer?.startsWith("/variables") || location.jsonPointer?.startsWith("/outputMappings")) return;
      const nodeId = location.referenceKey || nodeIdAtJsonPointer(payload, location.jsonPointer);
      if (!nodeId || nodeId === root.nodeId) {
        if (!location.jsonPointer?.startsWith("/rootActivity")) return;
        event.preventDefault();
        setScopePath([]);
        setSelectedNodeId(null);
        pendingDiagnosticFocusRef.current?.complete(unsupportedGraphFocus());
        pendingDiagnosticFocusRef.current = { target: "root", complete: event.detail.complete };
        setDiagnosticFocusVersion(version => version + 1);
        return;
      }
      const targetPath = findNodeScopePath(root, nodeId, activity => nodeLabel(activity, catalogByVersion), catalogByVersion);
      if (!targetPath) return;
      event.preventDefault();
      const targetScope = resolveScope(root, targetPath, catalogByVersion);
      const selectionId = targetScope?.slot.mode === "bpmn"
        ? readBpmnElements(targetScope.owner).find(element => element.childNodeId === nodeId)?.elementId
        : nodeId;
      if (!selectionId) return;
      setScopePath(targetPath);
      setSelectedNodeId(selectionId);
      if (location.jsonPointer?.endsWith("/inputs")) {
        setActiveRightPanelId("inspector");
        setActiveInspectorTabId("inputs");
        setInspectorCollapsed(false);
      }
      pendingDiagnosticFocusRef.current?.complete(unsupportedGraphFocus());
      pendingDiagnosticFocusRef.current = { target: selectionId, complete: event.detail.complete };
      setDiagnosticFocusVersion(version => version + 1);
    };
    editor.addEventListener(activityGraphDiagnosticFocusEvent, focusDiagnostic);
    return () => editor.removeEventListener(activityGraphDiagnosticFocusEvent, focusDiagnostic);
  }, [catalogByVersion, payload, root, setInspectorCollapsed]);

  useEffect(() => {
    const pending = pendingDiagnosticFocusRef.current;
    if (!pending || !editorRef.current) return;
    // Scope navigation rebuilds the canvas asynchronously. Observe its DOM mirror rather than
    // reporting an unsupported location before React Flow has mounted the newly addressed node.
    const editor = editorRef.current;
    const complete = (result: StudioActivityDiagnosticFocusResult) => {
      if (pendingDiagnosticFocusRef.current !== pending) return;
      pendingDiagnosticFocusRef.current = null;
      observer.disconnect();
      window.clearTimeout(timeout);
      pending.complete(result);
    };
    const focus = () => {
      const target = pending.target === "root"
        ? editor.querySelector<HTMLElement>("[data-graph-root-location]")
        : [...editor.querySelectorAll<HTMLElement>("[data-graph-node-id], .wf-sequence-step[data-id]")]
          .find(element => element.dataset.graphNodeId === pending.target || element.dataset.id === pending.target);
      if (!target) return;
      target.focus();
      if (document.activeElement !== target) return;
      target.scrollIntoView?.({ block: "center", inline: "center" });
      complete({ kind: "focused", announcement: "Focused the provider-owned Activity Graph location. Use Return to diagnostic to restore the diagnostics context." });
    };
    const observer = new MutationObserver(focus);
    observer.observe(editor, { childList: true, subtree: true, attributes: true, attributeFilter: ["style", "tabindex"] });
    const timeout = window.setTimeout(() => complete(unsupportedGraphFocus()), 2000);
    focus();
    return () => { observer.disconnect(); window.clearTimeout(timeout); };
  }, [diagnosticFocusVersion, scopePath, selectedNodeId]);

  useEffect(() => () => {
    pendingDiagnosticFocusRef.current?.complete(unsupportedGraphFocus());
    pendingDiagnosticFocusRef.current = null;
  }, []);

  const confirmGraphChange = async (message: string, confirmLabel: string) => {
    const originalContext = confirmationContextRef.current;
    const confirmed = await getDialogs().confirm({ message, confirmLabel, tone: "danger" });
    const currentContext = confirmationContextRef.current;
    return confirmed
      && !currentContext.readOnly
      && currentContext.value === originalContext.value
      && currentContext.scopePath === originalContext.scopePath
      && currentContext.selectedNodeId === originalContext.selectedNodeId;
  };
  const chooseRoot = async (activityVersionId: string) => {
    const activity = catalogByVersion.get(activityVersionId);
    if (!activity || !supportsActivityGraphAuthoring(activity) || activityVersionId === root.activityVersionId) return;
    if (root.activityVersionId && !await confirmGraphChange("Replace the root activity and all nested graph content? This change will autosave.", "Replace")) return;
    setScopePath([]);
    setSelectedNodeId(null);
    const nextRoot = createActivityNode(activity, root.nodeId || "root");
    commitDocument(replaceGraphRootAndClearOutcomes(value, nextRoot));
  };
  const deleteSelected = async () => {
    if (isBpmnSlot) {
      // Delete the ELEMENT through the canvas so its sequence flows go with it; dropping a bound
      // activity alone would leave an element pointing at a childNodeId that no longer exists, and a
      // pure structure element has no activity to drop in the first place.
      const elementNode = nodes.find(node => node.id === selectedNodeId);
      if (!elementNode) return;
      const message = selected
        ? "Delete this element, the activity it binds, and any nested graph content? This change will autosave."
        : "Delete this BPMN element and its sequence flows? This change will autosave.";
      if (!await confirmGraphChange(message, "Delete")) return;
      interactions.onNodesDelete([elementNode]);
      return;
    }
    if (!selected) return;
    if (!await confirmGraphChange("Delete this activity and any nested graph content? This change will autosave.", "Delete")) return;
    updateOwnerActivities(activities.filter(activity => activity.nodeId !== selected.nodeId));
    setSelectedNodeId(null);
  };
  const deleteSequenceActivity = async (nodeId: string) => {
    if (readOnly || slot?.mode !== "sequence" || slot.cardinality !== "many") return;
    const node = nodes.find(candidate => candidate.id === nodeId);
    if (!node || !await confirmGraphChange("Delete this activity and any nested graph content? This change will autosave.", "Delete")) return;
    interactions.onNodesDelete([node]);
    if (nodes.length === 1) {
      window.requestAnimationFrame(() => interactions.canvasRef.current?.focus({ preventScroll: true }));
    }
  };
  const duplicateSequenceActivity = (nodeId: string) => {
    if (readOnly || slot?.mode !== "sequence" || slot.cardinality !== "many") return;
    const snapshot = snapshotSelectedActivities({
      selectedNodeIds: [nodeId],
      scopeActivities: activities,
      scopeOwner: owner,
      catalog: catalogByVersion,
      layout: activityGraphDocumentAdapter.readLayout(value),
      presentation: value.activityPresentation ?? []
    });
    if (!snapshot) return;
    const draft: WorkflowDraft = {
      id: draftId,
      definitionId,
      state: { rootActivity: root },
      layout: activityGraphDocumentAdapter.readLayout(value),
      activityPresentation: value.activityPresentation ?? [],
      validationErrors: []
    };
    const plan = planActivityDuplicate({ resourceKind: "activity-definition", snapshot, draft, frames: scopeFrames, catalog: catalogByVersion });
    if (!plan?.activities.length) return;
    const duplicate = applyActivityDuplicatePlan(draft, scopeFrames, plan, catalogByVersion, nodeId);
    const nextRoot = duplicate?.state.rootActivity;
    if (!duplicate || !nextRoot) return;
    commitDocument(activityGraphDocumentAdapter.replaceGraph({ ...value, activityPresentation: duplicate.activityPresentation }, nextRoot, duplicate.layout));
    const duplicatedNodeId = plan.selectedNodeIds[0] ?? null;
    setSelectedNodeId(duplicatedNodeId);
    if (duplicatedNodeId) interactions.queueCanvasNodeFocus(duplicatedNodeId);
  };
  const moveSelected = (offset: -1 | 1) => {
    if (!selected) return;
    const target = selectedIndex + offset;
    if (selectedIndex < 0 || target < 0 || target >= activities.length) return;
    const next = [...activities];
    [next[selectedIndex], next[target]] = [next[target], next[selectedIndex]];
    updateOwnerActivities(next);
  };
  const updateSelected = (nextSelected: ActivityNode) => {
    const nextRoot = updateActivity(root, nextSelected.nodeId, () => nextSelected, catalogByVersion);
    commitRoot(nextRoot);
  };
  const addCollectionSlotItem = (ownerNodeId: string, collection: CollectionSlot) => {
    if (readOnly) return;
    commitRoot(updateActivity(root, ownerNodeId, current => {
      const live = getCollectionSlots(current, catalogByVersion.get(current.activityVersionId)).find(candidate => candidate.property === collection.property);
      return live ? addCollectionItem(current, live) : current;
    }, catalogByVersion));
    setSelectedNodeId(nodes.find(node => node.id === ownerNodeId || (node.data as unknown as BpmnNodeData).boundActivity?.nodeId === ownerNodeId)?.id ?? ownerNodeId);
    setActiveRightPanelId("inspector");
    setActiveInspectorTabId("slots");
    setInspectorCollapsed(false);
  };
  const inspectedNode = selected ?? owner;
  // Keep raw editor text: normalizing here removes a space before the next word is typed.
  const inspectedPresentation = value.activityPresentation?.find(record => record.nodeId === inspectedNode.nodeId);
  const inspectedCatalogItem = selected ? selectedCatalogItem : ownerCatalogItem;
  const inspectedDescriptor = inspectedCatalogItem ? toActivityDescriptor(inspectedCatalogItem) : null;
  const inspectedSlots = inspectedNode ? getChildSlots(inspectedNode, catalogByVersion) : [];
  const inspectedSupportsVariables = selected
    ? supportsScopedVariables(selected, selectedCatalogItem)
    : scopePath.length === 0 || supportsScopedVariables(owner, ownerCatalogItem);
  const scopedVariableAnalysis = {
    visibleVariables,
    shadowingWarnings: [],
    status: "ready" as const
  };
  const replaceInspectedSlotActivity = (ownerNodeId: string, targetSlot: ChildSlot, label: string, activity: ActivityCatalogItem) => {
    const next = createActivityNode(activity, createNodeId(activity));
    const nextRoot = updateActivity(
      root,
      ownerNodeId,
      current => replaceSlotActivities(current, targetSlot, [next]),
      catalogByVersion
    );
    commitRoot(nextRoot);
    enterChildSlot(ownerNodeId, { ...targetSlot, activities: [next] }, label);
  };

  const contributedPanelTabs = supportedPanels.map(panel => {
    const Panel = panel.component;
    return {
      id: panel.id,
      title: panel.title,
      side: panel.side,
      order: panel.order ?? 500,
      icon: null,
      render: () => <Panel context={panelContext} />
    };
  });
  const leftPanelTabs: WorkflowEditorPanelTab[] = [
    {
      id: "activities",
      title: elements.length ? "Elements" : "Activities",
      order: 0,
      icon: <Boxes size={15} />,
      render: () => (
        <div className="ad-graph-palette">
          <section tabIndex={-1} className="ad-graph-scope-owner"><span>Activity graph</span><strong>{ownerCatalogItem ? getActivityDisplay(ownerCatalogItem) : "Choose a composition"}</strong><small>The root owns this graph scope and is not a canvas node.</small></section>
          {catalogQuery.isPending ? <span role="status">Loading the authorized activity catalog…</span> : null}
          {catalogQuery.isError ? <span role="alert">The activity catalog is unavailable. Existing graph state remains unchanged.</span> : null}
          {!root.activityVersionId ? <div className="ad-graph-root-options" role="group" aria-label="Graph composition">{availableActivities.filter(activity => getChildSlots(createActivityNode(activity, "root"), activity).length > 0).map(activity => <button key={activity.activityVersionId} type="button" onClick={() => chooseRoot(activity.activityVersionId)} disabled={readOnly || !designerViewIsActive}>{getActivityDisplay(activity)}</button>)}</div> : null}
          {inlineSteps ? null : <ActivityPalettePanel
            paletteSearch={paletteSearch}
            onSearchChange={setPaletteSearch}
            groups={filteredPaletteGroups}
            elements={elements}
            onElementClick={interactions.onElementClick}
            onElementDragStart={interactions.onElementDragStart}
            onElementDragEnd={interactions.onElementDragEnd}
            onElementPointerDown={interactions.onElementPointerDown}
            expandedCategories={expandedCategories}
            disabled={readOnly || !designerViewIsActive}
            onToggleCategory={category => setExpandedCategories(current => {
              const next = new Set(current);
              if (next.has(category)) next.delete(category);
              else next.add(category);
              return next;
            })}
            onActivityClick={interactions.onPaletteClick}
            onActivityDragStart={interactions.onPaletteDragStart}
            onActivityDragEnd={interactions.onPaletteDragEnd}
            onActivityPointerDown={interactions.onPalettePointerDown}
          />}
        </div>
      )
    },
    ...contributedPanelTabs.filter(tab => tab.side === "left")
  ].sort(compareWorkflowPanelTabs);
  const rightPanelTabs: WorkflowEditorPanelTab[] = [
    {
      id: "inspector",
      title: "Inspector",
      order: 0,
      icon: <ListTree size={15} />,
      render: () => (
        <>
          {/* A pure BPMN structure element has no bound activity, but is still removable. */}
          {selected || selectedBpmnElement ? <div className="ad-graph-node-actions" role="group" aria-label="Selected activity actions">
            {/* Ordering is a slot-list concept; a BPMN process is ordered by its sequence flows. */}
            <StudioButton variant="ghost" size="sm" aria-label={slot?.mode === "sequence" ? "Move activity up" : "Move activity left"} onClick={() => moveSelected(-1)} disabled={readOnly || isBpmnSlot || selectedIndex <= 0}>{slot?.mode === "sequence" ? <ArrowUp size={15} aria-hidden="true" /> : <ArrowLeft size={15} aria-hidden="true" />}</StudioButton>
            <StudioButton variant="ghost" size="sm" aria-label={slot?.mode === "sequence" ? "Move activity down" : "Move activity right"} onClick={() => moveSelected(1)} disabled={readOnly || isBpmnSlot || selectedIndex < 0 || selectedIndex === activities.length - 1}>{slot?.mode === "sequence" ? <ArrowDown size={15} aria-hidden="true" /> : <ArrowRight size={15} aria-hidden="true" />}</StudioButton>
            <StudioButton size="sm" className="danger" onClick={deleteSelected} disabled={readOnly}><Trash2 size={15} aria-hidden="true" /> Delete</StudioButton>
          </div> : null}
          {!selectedSupported ? <span role="alert">This existing nested structure is preserved but cannot be structurally edited here.</span> : null}
          {!ownerSupported ? <span role="alert">This existing multi-slot structure is preserved but cannot be structurally edited by this graph host.</span> : null}
          {bpmnInspectorProps && !selected ? <BpmnElementInspector {...bpmnInspectorProps} /> : <InspectorPanel
            bpmnRoutingPanel={bpmnInspectorProps && selected ? <BpmnElementConfiguration {...bpmnInspectorProps} showElementName={false} /> : undefined}
            bpmnDetailsPanel={bpmnInspectorProps && selected ? <BpmnElementNameField element={bpmnInspectorProps.element} onChangeElement={bpmnInspectorProps.onChangeElement} readOnly={bpmnInspectorProps.readOnly} label="BPMN element name" /> : undefined}
            key={`${inspectedNode?.nodeId ?? "no-activity"}:${selected ? "selected" : "owner"}`}
            context={context}
            workflowState={workflowState}
            selectedNode={inspectedNode}
            selectedNodeLabel={resolveActivityLabel(indexActivityPresentation(value.activityPresentation).get(inspectedNode?.nodeId ?? ""), inspectedCatalogItem, inspectedNode?.nodeId ?? "Activity graph")}
            selectedPresentation={inspectedPresentation}
            onSelectedPresentationChange={inspectedNode ? presentation => {
              if (readOnly) return;
              commitDocument({ ...value, activityPresentation: updateActivityPresentation(value.activityPresentation ?? [], inspectedNode.nodeId, presentation) });
            } : undefined}
            selectedActivityType={inspectedDescriptor?.typeName ?? inspectedCatalogItem?.activityTypeKey ?? "Unknown"}
            selectedDescriptor={inspectedDescriptor}
            selectedNodeAvailability={null}
            selectedSlots={inspectedSlots}
            inspectingScopeOwner={!selected}
            catalog={supportedActivities}
            choicesForSlot={choicesForSlot}
            placementNotice={selected ? activityPaletteNotice(selectedCatalogItem, paletteContext) : undefined}
            catalogByVersion={catalogByVersion}
            selectedSupportsScopedVariables={inspectedSupportsVariables}
            readOnly={readOnly}
            variablesPanel={!selected && scopePath.length === 0 ? (
              <ActivityGraphVariablesEditor context={context} value={value} readOnly={readOnly} onChange={commitDocument} />
            ) : undefined}
            propertyEditors={propertyEditors}
            expressionEditors={expressionEditors}
            expressionDescriptors={expressionState.descriptors}
            expressionDescriptorStatus={expressionState.status}
            descriptorStatus={catalogQuery.isPending ? "loading" : catalogQuery.isError ? "failed" : "ready"}
            onRetryExpressionDescriptors={expressionState.retry}
            scopedVariableAnalysis={scopedVariableAnalysis}
            activeTabId={activeInspectorTabId}
            onActiveTabChange={setActiveInspectorTabId}
            onSelectedActivityChange={updateSelected}
            onEnterSlot={(ownerNodeId, childSlot, label) => enterChildSlot(ownerNodeId, childSlot, label)}
            onReplaceSlotActivity={replaceInspectedSlotActivity}
          />}
        </>
      )
    },
    ...contributedPanelTabs.filter(tab => tab.side === "right")
  ].sort(compareWorkflowPanelTabs);
  const activeLeftPanel = leftPanelTabs.find(tab => tab.id === activeLeftPanelId) ?? leftPanelTabs[0];
  const activeRightPanel = rightPanelTabs.find(tab => tab.id === activeRightPanelId) ?? rightPanelTabs[0];
  const isSequenceSlot = slot?.mode === "sequence" && slot.cardinality === "many";
  const connectMenu = interactions.connectMenu ? (
    <ConnectMenu
      clientX={interactions.connectMenu.clientX}
      clientY={interactions.connectMenu.clientY}
      activities={availableActivities}
      elements={interactions.connectMenu.kind === "fromEmpty" ? elements : emptyGraphElements}
      onPick={activity => {
        // Empty single slots assign an activity; use the same descent as the cards and inspector.
        if (slot?.cardinality === "single" && activities.length === 0 && interactions.connectMenu?.kind === "fromEmpty") {
          interactions.setConnectMenu(null);
          placeActivity(activity);
        } else {
          interactions.onConnectMenuPick(activity);
        }
      }}
      onPickElement={interactions.onConnectMenuPickElement}
      onClose={() => interactions.setConnectMenu(null)}
    />
  ) : null;
  const canvasCommandBar = <WorkflowCanvasCommandBar
    ariaLabel="Activity Graph canvas tools"
    undoLabel="Undo Activity Graph edit"
    redoLabel="Redo Activity Graph edit"
    autoLayoutLabel="Auto-layout Activity Graph"
    undoTitle="Undo Activity Graph edit"
    redoTitle="Redo Activity Graph edit"
    autoLayoutTitle="Auto-layout Activity Graph"
    canUndo={!readOnly && canUndo}
    canRedo={!readOnly && canRedo}
    canAutoLayout={!readOnly && !isSequenceSlot && interactions.canAutoLayout}
    onUndo={undo}
    onRedo={redo}
    onAutoLayout={interactions.autoLayout}
    canvasToolsSlot={setNativeBlockToolsHost}
  />;

  return <WorkflowReferenceAuthoringProvider inputBindingTarget="referenceKey" workflowState={workflowState} workflowInputs={publicInputs} visibleVariables={visibleVariables} status="ready">
  <div ref={editorRef} className="ad-graph-editor" data-provider-diagnostic-focus-root>
    <GraphAuthoringWorkbench
      resourceKind="activity-definition-graph"
      className={`ad-graph-workspace${designerViewIsActive ? "" : " ad-graph-interface-workspace"}`}
      layout={sidePanelLayout}
      palette={{
        ariaLabel: elements.length ? "Elements panel" : "Activities panel",
        tabLabel: elements.length ? "Elements panel tabs" : "Activities panel tabs",
        tabs: leftPanelTabs,
        activeTabId: activeLeftPanel.id,
        onSelect: setActiveLeftPanelId
      }}
      canvas={<main className="wf-canvas-shell ad-graph-canvas" aria-label="Activity Graph designer" tabIndex={-1} data-graph-root-location="">
        <div ref={authoringTabsHostRef?.setTablistHost} className="wf-canvas-tabs ad-authoring-canvas-tabs" />
        <div className="ad-graph-center-content">
        <section
          id={authoringTabsHostRef?.designerPanelId}
          className="ad-graph-designer-panel"
          role={authoringTabsHostRef ? "tabpanel" : undefined}
          aria-label={authoringTabsHostRef ? "Designer" : undefined}
          aria-labelledby={authoringTabsHostRef?.designerTabId}
          hidden={Boolean(authoringTabsHostRef && authoringTabsHostRef.activeView !== "designer")}
        >
        <ScopeBreadcrumb
          frames={presentationScopeFrames(root, scopeFrames, catalogByVersion, value.activityPresentation)}
          onNavigate={nextFrames => {
            setScopePath(nextFrames);
            setSelectedNodeId(null);
          }}
        />
        {scopePath.length > 0 ? <div className="ad-graph-scope-label"><span>{ownerCatalogItem ? getActivityDisplay(ownerCatalogItem) : "Activity graph"}</span><strong>{slot?.label ?? "Leaf implementation"}</strong></div> : null}
        {canvasToolbarHost ? createPortal(canvasCommandBar, canvasToolbarHost) : canvasCommandBar}
        <NativeBlockCommands
          toolbarHost={nativeBlockToolsHost}
          endpoint={context}
          promotion={blockPromotion}
          context={{
            document: { rootActivity: root, layout: activityGraphLayoutToDesign(value.layout), activityPresentation: value.activityPresentation ?? [] },
            catalog, scope: scopeFrames, canEdit: !readOnly && blockAuthority?.canEdit === true && !catalogQuery.isPending && !catalogQuery.isError,
            referenceContext: [contract, Object.fromEntries(Object.entries(payload).filter(([key]) => key !== "rootActivity"))],
            sourceKey: JSON.stringify([blockAuthority?.sourceKey, value, nodes.filter(node => node.selected).map(node => node.id), selectedNodeId]),
            expressionScopePreservation: composeExpressionScopePreservation(expressionEditors)
          }}
          selectedNodeIds={nodes.filter(node => node.selected).map(node => node.id)}
          createPosition={nextNativeBlockPosition(nodes, selectedNodeId)}
          validate={async document => blockAuthority ? blockAuthority.validate({ ...activityGraphDocumentAdapter.replaceGraph(value, document.rootActivity, document.layout), activityPresentation: document.activityPresentation }) : { state: "unavailable", messages: [] }}
          apply={(document, selection, isCurrent) => {
            if (!isCurrent() || readOnly || !blockAuthority?.canApply()) throw new Error("The resource changed before commit.");
            commitDocument({ ...activityGraphDocumentAdapter.replaceGraph(value, document.rootActivity, document.layout), activityPresentation: document.activityPresentation });
            interactions.selectNodes(selection);
            if (selection[0]) interactions.queueCanvasNodeFocus(selection[0]);
          }}
          open={nodeId => {
            const node = activities.find(item => item.nodeId === nodeId);
            const child = node && getChildSlots(node, catalogByVersion).find(item => item.property === "activities");
            if (node && child) enterChildSlot(nodeId, child, slotCrumbLabel(resolveActivityLabel(indexActivityPresentation(value.activityPresentation).get(nodeId), catalogByVersion.get(node.activityVersionId), nodeId), child));
          }}
        />
        {isSequenceSlot ? <SequenceDesigner
          nodes={nodes.filter(node => node.type !== "bpmnElement")}
          selectedNodeId={selectedNodeId}
          readOnly={readOnly}
          canvasRef={interactions.canvasRef}
          onSelect={setSelectedNodeId}
          onSelectMany={interactions.selectNodes}
          onInsert={interactions.openSequenceInsertMenu}
          onDropActivity={(activityVersionId, index) => {
            const activity = catalogByVersion.get(activityVersionId);
            if (activity) interactions.insertSequenceActivity(activity, index);
          }}
          onMove={interactions.moveSequenceActivity}
          onDelete={deleteSequenceActivity}
          onDuplicate={duplicateSequenceActivity}
          onAddCollectionItem={addCollectionSlotItem}
          onOpenSlot={(ownerNodeId, ownerLabel, childSlot) =>
            enterChildSlot(ownerNodeId, childSlot, slotCrumbLabel(ownerLabel, childSlot))}
        >
          {connectMenu}
        </SequenceDesigner> : slot ? <GraphAuthoringCanvas
          canvasRef={interactions.canvasRef}
          canvasProps={{
            onDragOver: interactions.onCanvasDragOver,
            onDragLeave: interactions.onCanvasDragLeave,
            onDrop: interactions.onCanvasDrop
          }}
          edgeActions={interactions.edgeActions}
          nodeResize={slot.mode === "flowchart" && !readOnly ? interactions.resizeNode : null}
          collectionAction={readOnly ? null : addCollectionSlotItem}
          slotNavigation={(ownerNodeId, ownerLabel, childSlot) =>
            enterChildSlot(ownerNodeId, childSlot, slotCrumbLabel(ownerLabel, childSlot))}
          reactFlowProps={{
            nodes: accessibleNodes,
            edges: interactions.accessibleEdges,
            onInit: interactions.setReactFlowInstance,
            onMoveEnd: interactions.onMoveEnd,
            onNodesChange: interactions.onNodesChange,
            onEdgesChange: interactions.onEdgesChange,
            onNodesDelete: interactions.onNodesDelete,
            onEdgesDelete: interactions.onEdgesDelete,
            onConnect: interactions.onConnect,
            onConnectStart: interactions.canCreateActivityFromPort ? interactions.onConnectStart : undefined,
            onConnectEnd: interactions.canCreateActivityFromPort ? interactions.onConnectEnd : undefined,
            onReconnect: slot.mode === "flowchart" || slot.mode === "bpmn" ? interactions.onReconnect : undefined,
            isValidConnection: interactions.isValidConnection,
            onDragOver: interactions.onCanvasDragOver,
            onDragLeave: interactions.onCanvasDragLeave,
            onDrop: interactions.onCanvasDrop,
            onPaneClick: () => setSelectedNodeId(null),
            onNodeClick: (_, node) => interactions.inspectSelectedNode(node.id),
            onNodeDragStop: interactions.commitLayout,
            nodesConnectable: interactions.canCreateActivityFromPort,
            nodesDraggable: !readOnly,
            deleteKeyCode: readOnly ? null : ["Backspace", "Delete"]
          }}
          overlays={<>
            {nodes.length === 0 && scopePath.length > 0 ? (
              <SlotEmptyState
                slotLabel={slot.label}
                catalog={availableActivities}
                onPickActivity={activity => placeActivity(activity)}
                onBrowseAll={interactions.openEmptyConnectMenu}
              />
            ) : inlineSteps ? (
              <AddStepButton disabled={readOnly} onOpen={interactions.openAddStepMenu} />
            ) : nodes.length > 0 ? null : slot.mode === "flowchart" || slot.mode === "bpmn" ? (
              <button type="button" className="wf-empty-canvas-add" onClick={() => interactions.openEmptyConnectMenu()} disabled={readOnly}>
                <Plus size={15} /> Add activity
              </button>
            ) : (
              <div className="ad-graph-empty"><strong>{slot.label} is empty</strong><span>{isBpmnSlot
                ? "Add a BPMN shape, or an authorized activity from the palette, to compose this process."
                : "Choose an authorized activity from the palette to compose this graph."}</span></div>
            )}
            {connectMenu}
          </>}
        /> : <div
          ref={interactions.canvasRef}
          className="wf-canvas ad-graph-canvas-placeholder"
          onDragOver={interactions.onCanvasDragOver}
          onDragLeave={interactions.onCanvasDragLeave}
          onDrop={interactions.onCanvasDrop}
        >
          <div className="ad-graph-empty"><strong>{root.activityVersionId ? "Leaf implementation" : "Choose a composition"}</strong><span>{root.activityVersionId ? "This activity does not own a child graph scope." : "Drop a Flowchart, Sequence, or BPMN activity here — or pick one from the palette — to begin."}</span></div>
        </div>}
        </section>
        <div ref={authoringTabsHostRef?.setCenterViewHost} className="ad-graph-authoring-view-host" hidden={authoringTabsHostRef?.activeView === "designer"} />
        </div>
      </main>}
      inspector={{
        ariaLabel: "Inspector panel",
        tabLabel: "Inspector panel tabs",
        tabs: rightPanelTabs,
        activeTabId: activeRightPanel.id,
        onSelect: setActiveRightPanelId
      }}
    />
  </div>
  </WorkflowReferenceAuthoringProvider>;
}

function activityGraphAssignedOutputNames(root: ActivityNode, catalog: Map<string, ActivityCatalogItem>): Set<string> {
  return new Set(getActivityGraphOutputSetters(root, catalog).flatMap(setter => setter.outputName === null ? [] : [setter.outputName]));
}

// These are the expression syntaxes evaluated by GraphActivity at its completion checkpoint.
const graphOutputSyntaxes = new Set(["literal", "object", "input", "variable", "javascript"]);

export function ActivityGraphOutputMappingEditor({
  draftId,
  output,
  mapping,
  assignedBySetOutput,
  embedded = false,
  changingSource = true,
  preserveValue = false,
  expressionDescriptors,
  expressionDescriptorStatus,
  expressionEditors,
  root,
  readOnly,
  onChange
}: {
  draftId: string;
  output: NonNullable<StudioActivityDefinitionContract["outputs"]>[number];
  mapping: ActivityGraphOutputMapping | undefined;
  assignedBySetOutput: boolean;
  embedded?: boolean;
  changingSource?: boolean;
  preserveValue?: boolean;
  expressionDescriptors: StudioExpressionDescriptor[];
  expressionDescriptorStatus: "loading" | "ready" | "failed";
  expressionEditors: StudioExpressionEditorContribution[];
  root: ActivityNode;
  readOnly: boolean;
  onChange(source: ActivityGraphOutputMapping["source"] | null): void;
}) {
  const valueReadOnly = readOnly || preserveValue;
  const descriptor = useMemo<StudioActivityInputDescriptor>(() => ({
    name: output.name,
    referenceKey: output.referenceKey,
    typeName: readTypeAlias(output.type),
    displayName: output.displayName ?? output.name,
    description: output.description
  }), [output]);
  const available = useMemo(() => expressionDescriptors.flatMap(expression => {
    const candidateContext = {
      syntax: expression.type,
      surface: "inline" as const,
      descriptor,
      activity: root,
      expressionDescriptors,
      readOnly
    };
    const contribution = expressionEditors.find(item =>
      item.surfaces.inline && item.supports(candidateContext));
    return contribution ? [{ descriptor: expression, contribution }] : [];
  }), [descriptor, expressionDescriptors, expressionEditors, readOnly, root]);
  const supportedSources = available.filter(item => graphOutputSyntaxes.has(item.descriptor.type.toLowerCase()));
  const [replacementSource, setReplacementSource] = useState<string | null>(null);
  const outputSource = useRef<HTMLDivElement>(null);
  const replacementInput = useRef<HTMLTextAreaElement>(null);
  const replacementButton = useRef<HTMLButtonElement>(null);
  const replacementOpen = !valueReadOnly && replacementSource !== null;
  useEffect(() => {
    if (replacementOpen) replacementInput.current?.focus();
  }, [replacementOpen]);
  const authoredSyntax = mapping?.source.syntax ?? "";
  const javaScript = authoredSyntax.toLowerCase() === "javascript";
  const currentSyntax = javaScript ? "JavaScript" : authoredSyntax;
  const storedValue = mapping?.source.value;
  const stableInputKeys = javaScript && isRecord(storedValue) && storedValue.inputBinding === "referenceKey" && typeof storedValue.source === "string";
  const expressionValue = stableInputKeys ? storedValue.source : storedValue;
  const storeValue = (syntax: string, source: unknown, stable: boolean) =>
    syntax === "JavaScript" && stable ? { source: typeof source === "string" ? source : "", inputBinding: "referenceKey" } : source;
  const active = available.find(item => item.descriptor.type === currentSyntax);
  const supportedMapping = graphOutputSyntaxes.has(currentSyntax.toLowerCase());
  const Editor = active?.contribution.surfaces.inline;
  const context = {
    syntax: currentSyntax,
    surface: "inline" as const,
    descriptor,
    activity: root,
    expressionDescriptors,
    readOnly,
    editorSessionScope: `activity-output:${draftId}:${output.referenceKey}`
  };
  const diagnostics = active?.contribution.diagnostics?.(context, expressionValue) ?? [];

  const defaultSource = embedded
    ? ["Literal", "Input", "Variable"].map(type => supportedSources.find(item => item.descriptor.type === type)).find(Boolean) ?? supportedSources[0]
    : supportedSources[0];
  const add = () => {
    const first = defaultSource;
    if (!first) return;
    const nextContext = { ...context, syntax: first.descriptor.type };
    onChange({
      syntax: first.descriptor.type,
      value: storeValue(first.descriptor.type, first.contribution.createDefaultValue?.(nextContext) ?? null, true)
    });
  };
  const changeSyntax = (syntax: string) => {
    const next = supportedSources.find(item => item.descriptor.type === syntax);
    if (!next) return;
    const nextContext = { ...context, syntax };
    onChange({
      ...(mapping?.source ?? {}),
      syntax,
      value: storeValue(syntax, next.contribution.createDefaultValue?.(nextContext) ?? null, true)
    });
  };

  return (
    <article className={`ad-graph-output-mapping${embedded ? " is-embedded" : ""}`} data-output-reference-key={output.referenceKey}>
      {!embedded ? <header><div><strong>{output.displayName || output.name}</strong><small>{output.isRequired ? "Required" : "Optional"}</small></div>{mapping ? <StudioButton variant="ghost" size="sm" onClick={() => onChange(null)} disabled={readOnly || replacementOpen}>Remove connection</StudioButton> : null}</header> : mapping && changingSource ? <StudioButton variant="ghost" size="sm" onClick={() => onChange(null)} disabled={readOnly || replacementOpen}>Remove connection</StudioButton> : null}
      {mapping && assignedBySetOutput ? <span role="alert">This output also has a Set Output assignment. Remove this connection or the assignment before publishing.</span> : null}
      <div data-output-source ref={outputSource} tabIndex={-1}>{!mapping ? <>
        {assignedBySetOutput ? <span className="wf-muted">Assigned in the designer with Set Output.</span> : output.isRequired ? <span role="alert">Assign this required output with Set Output, or choose a value here.</span> : <span className="wf-muted">No value is configured.</span>}
        <StudioButton size="sm" onClick={add} disabled={readOnly || !defaultSource}>{embedded ? "Choose value" : "Set value"}</StudioButton>
      </> : <>
        {changingSource ? <StudioField label={<><span>{embedded ? "Expression type" : "Value source"}</span></>}><select value={currentSyntax} onChange={event => changeSyntax(event.target.value)} disabled={valueReadOnly || replacementOpen}><option value="">Select an expression type</option>{currentSyntax && !supportedMapping ? <option value={currentSyntax} disabled>{currentSyntax}</option> : null}{supportedSources.map(item => <option key={item.descriptor.type} value={item.descriptor.type}>{item.descriptor.displayName || item.descriptor.type}</option>)}</select></StudioField> : <p className="ad-output-source-kind">{active?.descriptor.displayName || currentSyntax}</p>}
        {!supportedMapping ? <span role="alert">Graph outputs cannot evaluate <code>{currentSyntax}</code>. Choose another expression type to replace this value.</span> : null}
        {javaScript && Editor && !stableInputKeys && typeof expressionValue === "string" && !valueReadOnly ? <div>
          {replacementSource === null ? <>
            <p className="wf-muted">This expression uses input names.</p>
            <StudioButton ref={replacementButton} size="sm" onClick={() => setReplacementSource("")}>Replace with stable-key expression</StudioButton>
          </> : <>
            <StudioField label="Current expression using input names">
              <textarea value={expressionValue} readOnly />
            </StudioField>
            <StudioField label="Expression using stable input keys">
              <textarea ref={replacementInput} value={replacementSource} onChange={event => setReplacementSource(event.target.value)} />
            </StudioField>
            <StudioButton size="sm" disabled={!replacementSource.trim()} onClick={() => {
              onChange({ ...mapping.source, value: storeValue(currentSyntax, replacementSource, true) });
              setReplacementSource(null);
              requestAnimationFrame(() => outputSource.current?.focus());
            }}>Apply replacement</StudioButton>
            <StudioButton size="sm" onClick={() => {
              setReplacementSource(null);
              requestAnimationFrame(() => replacementButton.current?.focus());
            }}>Cancel</StudioButton>
          </>}
        </div> : null}
        {replacementOpen ? null : Editor ? <ExpressionEditorWithDataInsertion
          key={output.referenceKey}
          editor={Editor}
          contribution={active.contribution}
          ownerValue={expressionValue}
          reusableOutput={stableInputKeys ? "referenceKey" : "name"}
          descriptor={descriptor}
          syntax={currentSyntax}
          value={expressionValue}
          disabled={valueReadOnly || !supportedMapping}
          context={context}
          onChange={nextValue => onChange({ ...mapping.source, value: storeValue(currentSyntax, nextValue, stableInputKeys) })}
        /> : <span role="alert">No shared expression editor supports <code>{currentSyntax || "this expression"}</code>. The existing value is preserved.</span>}
        {diagnostics.map((diagnostic, index) => <span key={`${diagnostic.code ?? "diagnostic"}:${index}`} role={diagnostic.severity === "error" ? "alert" : "status"}>{diagnostic.message}</span>)}
      </>}
      </div>
      {!embedded ? <details className="ad-mapping-technical"><summary>Binding details</summary><small>Output key <code>{output.referenceKey}</code></small></details> : null}
      {expressionDescriptorStatus === "loading" ? <span role="status">Loading value sources…</span> : null}
      {expressionDescriptorStatus === "failed" ? <span role="alert">Expression types could not be loaded. Existing mappings remain unchanged.</span> : null}
    </article>
  );
}

export function useActivityGraphExpressionDescriptors(context: StudioActivityDefinitionImplementationEditorProps["context"]) {
  const [retryVersion, setRetryVersion] = useState(0);
  const [state, setState] = useState<{
    descriptors: StudioExpressionDescriptor[];
    status: "loading" | "ready" | "failed";
  }>({ descriptors: [], status: "loading" });

  useEffect(() => {
    let active = true;
    setState(current => ({ descriptors: current.descriptors, status: "loading" }));
    void listExpressionDescriptors(context).then(
      descriptors => {
        if (active) setState({ descriptors, status: "ready" });
      },
      () => {
        if (active) setState(current => ({ descriptors: current.descriptors, status: "failed" }));
      }
    );
    return () => {
      active = false;
    };
  }, [context, retryVersion]);

  return {
    ...state,
    retry: () => setRetryVersion(version => version + 1)
  };
}

export function toWorkflowInput(input: NonNullable<StudioActivityDefinitionContract["inputs"]>[number], capabilities: readonly ActivityContractTypeCapability[] = []): WorkflowInput {
  const type = isRecord(input.type) ? input.type : {};
  return {
    ...input,
    referenceKey: input.referenceKey,
    name: input.name,
    displayName: input.displayName || input.name,
    description: input.description ?? "",
    category: typeof input.category === "string" ? input.category : "",
    uiHint: typeof input.uiHint === "string" ? input.uiHint : "",
    storageDriverType: typeof input.storageDriverKey === "string" ? input.storageDriverKey : null,
    type: {
      alias: typeof type.alias === "string" ? type.alias : "Any",
      collectionKind: isCollectionKind(type.collectionKind) ? type.collectionKind : "Single",
      supportsNull: typeAllowsNull({ alias: typeof type.alias === "string" ? type.alias : "Any", collectionKind: isCollectionKind(type.collectionKind) ? type.collectionKind : "Single" }, capabilities)
    }
  };
}

export function toVisibleGraphVariable(value: unknown) {
  if (!isRecord(value)) return [];
  const referenceKey = typeof value.referenceKey === "string" ? value.referenceKey.trim() : "";
  const name = typeof value.name === "string" ? value.name.trim() : "";
  if (!referenceKey || !name) return [];
  // Inside a graph body the root scope is the graph, so its variables are referenced as workflow-scope
  // variables; placement remaps them to the placed graph. A Set in the body writes them (spec 1244).
  return [{ referenceKey, name, scopeId: WORKFLOW_SCOPE_ID, isWorkflowScope: true, scopeLabel: "activity graph" }];
}

function toVariableEditorRecords(values: unknown[]) {
  return values.map(value => {
    if (!isRecord(value)) return value;
    const initialValue = isRecord(value.initialValue) ? value.initialValue : null;
    return {
      ...value,
      storageDriverType: value.storageDriverKey ?? null,
      default: initialValue
        ? { expressionType: initialValue.syntax, value: initialValue.value }
        : null
    };
  });
}

export function toWorkflowVariables(values: unknown[]): VariableDefinition[] {
  return toVariableEditorRecords(values).flatMap(value => {
    if (!isRecord(value) ||
        typeof value.referenceKey !== "string" ||
        typeof value.name !== "string" ||
        !isRecord(value.type) ||
        typeof value.type.alias !== "string") return [];
    return [{
      ...value,
      referenceKey: value.referenceKey,
      name: value.name,
      type: {
        ...value.type,
        alias: value.type.alias,
        collectionKind: isCollectionKind(value.type.collectionKind) ? value.type.collectionKind : "Single"
      }
    } as VariableDefinition];
  });
}

function fromVariableEditorRecords(values: unknown[]) {
  return values.map(value => {
    if (!isRecord(value)) return value;
    const { storageDriverType, default: defaultValue, initialValue: _initialValue, ...rest } = value;
    return {
      ...rest,
      // An activity's variable always names its storage, also when the author left the default.
      storageDriverKey: typeof storageDriverType === "string" ? storageDriverType : workflowStateStorage,
      ...(isRecord(defaultValue) && { initialValue: { syntax: defaultValue.expressionType, value: defaultValue.value } })
    };
  });
}

function mergeCanvasLayout(
  layout: ReturnType<typeof activityGraphLayoutToDesign>,
  nodes: Node<WorkflowNodeData>[],
  removedNodeIds: Iterable<string> = []
) {
  const byNodeId = new Map(layout.map(record => [record.nodeId, record]));
  // Upserting the current nodes alone would strand a record for every node ever deleted, growing the
  // saved payload on each removal.
  for (const nodeId of removedNodeIds) byNodeId.delete(nodeId);
  for (const node of nodes) {
    const previous = byNodeId.get(node.id);
    byNodeId.set(node.id, {
      nodeId: node.id,
      x: node.position.x,
      y: node.position.y,
      width: persistedNodeWidth(node, previous?.width),
      height: previous?.height,
      additionalProperties: previous?.additionalProperties
    });
  }
  return [...byNodeId.values()];
}

export interface PinnedGraphNodePosition {
  nodeId: string;
  x: number;
  y: number;
}

export function reconcileGraphLayout(
  root: ActivityNode,
  catalog: Map<string, ActivityCatalogItem>,
  current: ReturnType<typeof activityGraphLayoutToDesign>,
  pinned?: PinnedGraphNodePosition
) {
  const activeNodeIds: string[] = [];
  const visit = (owner: ActivityNode) => {
    // A BPMN scope positions its ELEMENTS, not its slot activities. Collecting only activity ids here
    // would drop every element record the canvas wrote, so an inspector edit — which commits through
    // this path — would scatter the process back to default grid positions.
    for (const element of readBpmnElements(owner)) activeNodeIds.push(element.elementId);
    for (const child of getChildSlots(owner, catalog).flatMap(slot => slot.activities)) {
      activeNodeIds.push(child.nodeId);
      visit(child);
    }
  };
  visit(root);
  const currentByNodeId = new Map(current.map(record => [record.nodeId, record]));
  return activeNodeIds.map((nodeId, index) => {
    // A cursor-placed node keeps exactly where it was dropped; everything else falls back to its
    // recorded position, then to the grid.
    if (pinned && pinned.nodeId === nodeId) {
      return { nodeId, x: Math.round(pinned.x), y: Math.round(pinned.y) };
    }
    return currentByNodeId.get(nodeId) ?? {
      nodeId,
      x: 80 + index % 4 * 240,
      y: 80 + Math.floor(index / 4) * 160
    };
  });
}

function toGraphCanvasMode(slot: ChildSlot | undefined): GraphCanvasMode {
  if (!slot) return "none";
  return slot.mode === "flowchart" || slot.mode === "sequence" || slot.mode === "bpmn" ? slot.mode : "none";
}

function readTypeAlias(value: unknown) {
  return isRecord(value) && typeof value.alias === "string" ? value.alias : "Any";
}

function isCollectionKind(value: unknown): value is WorkflowInput["type"]["collectionKind"] {
  return typeof value === "string" && ["Single", "Array", "List", "HashSet"].includes(value);
}

export function normalizeActivityGraphPayload(value: unknown): ActivityGraphPayload {
  const payload = value && typeof value === "object" ? value as Partial<ActivityGraphPayload> : {};
  const root: Partial<ActivityNode> = payload.rootActivity && typeof payload.rootActivity === "object" ? payload.rootActivity : {};
  return {
    rootActivity: {
      ...root,
      nodeId: typeof root.nodeId === "string" ? root.nodeId : "root",
      activityVersionId: typeof root.activityVersionId === "string" ? root.activityVersionId : "",
      inputs: Array.isArray(root.inputs) ? root.inputs : [],
      outputs: Array.isArray(root.outputs) ? root.outputs : [],
      structure: root.structure ?? null
    },
    variables: Array.isArray(payload.variables) ? payload.variables : [],
    outputMappings: normalizeOutputMappings(payload.outputMappings),
    outcomeMappings: normalizeOutcomeMappings(payload.outcomeMappings)
  };
}

function normalizeOutputMappings(value: unknown): ActivityGraphOutputMapping[] {
  if (!Array.isArray(value)) return [];
  return value.flatMap(item => {
    if (!isRecord(item) || typeof item.outputReferenceKey !== "string" || !isRecord(item.source)) return [];
    const outputReferenceKey = item.outputReferenceKey.trim();
    const syntax = typeof item.source.syntax === "string" ? item.source.syntax.trim() : "";
    if (!outputReferenceKey || !syntax || !("value" in item.source)) return [];
    return [{
      ...item,
      outputReferenceKey,
      source: { ...item.source, syntax, value: item.source.value }
    }];
  });
}

export function canAddActivityGraphOutcomeMapping(
  mappings: ActivityGraphOutcomeMapping[],
  sourceOutcomeReferenceKey: string
) {
  return !mappings.some(mapping => mapping.sourceOutcomeReferenceKey === sourceOutcomeReferenceKey);
}

function normalizePayload(value: unknown) {
  return normalizeActivityGraphPayload(value);
}

function replaceGraphRootAndClearOutcomes(
  document: StudioActivityDefinitionImplementationEditorProps["value"],
  rootActivity: ActivityNode
) {
  const replaced = activityGraphDocumentAdapter.replaceGraph(document, rootActivity, []);
  return {
    ...replaced,
    payload: {
      ...(isRecord(document.payload) ? document.payload : {}),
      ...normalizePayload(replaced.payload),
      outcomeMappings: []
    }
  };
}

function normalizeOutcomeMappings(value: unknown): ActivityGraphOutcomeMapping[] {
  if (!Array.isArray(value)) return [];
  return value.flatMap(item => {
    if (!item || typeof item !== "object") return [];
    const mapping = item as Partial<ActivityGraphOutcomeMapping>;
    const sourceOutcomeReferenceKey = typeof mapping.sourceOutcomeReferenceKey === "string" ? mapping.sourceOutcomeReferenceKey.trim() : "";
    const boundaryOutcomeReferenceKey = typeof mapping.boundaryOutcomeReferenceKey === "string" ? mapping.boundaryOutcomeReferenceKey.trim() : "";
    return sourceOutcomeReferenceKey && boundaryOutcomeReferenceKey ? [{ sourceOutcomeReferenceKey, boundaryOutcomeReferenceKey }] : [];
  });
}

function outcomeName(choices: ActivityGraphOutcomeChoice[], referenceKey: string) {
  return choices.find(choice => choice.referenceKey === referenceKey)?.name ?? referenceKey;
}

function nodeIdAtJsonPointer(payload: ActivityGraphPayload, pointer: string | null | undefined) {
  if (!pointer?.startsWith("/")) return null;
  const segments = pointer.slice(1).split("/").map(segment => segment.replaceAll("~1", "/").replaceAll("~0", "~"));
  let current: unknown = payload;
  let closestNodeId: string | null = null;
  for (const segment of segments) {
    if (current && typeof current === "object" && !Array.isArray(current)) {
      const nodeId = (current as { nodeId?: unknown }).nodeId;
      if (typeof nodeId === "string" && nodeId) closestNodeId = nodeId;
      current = (current as Record<string, unknown>)[segment];
    } else if (Array.isArray(current) && /^\d+$/.test(segment)) {
      current = current[Number(segment)];
    } else {
      return closestNodeId;
    }
  }
  if (current && typeof current === "object" && !Array.isArray(current)) {
    const nodeId = (current as { nodeId?: unknown }).nodeId;
    if (typeof nodeId === "string" && nodeId) closestNodeId = nodeId;
  }
  return closestNodeId;
}

function activityGraphDocumentSignature(document: StudioActivityDefinitionImplementationEditorProps["value"]) {
  // Server normalization (trimmed strings and explicit nulls) acknowledges the same edit.
  // A different provider, layout, or presentation value still resets external-change history.
  return JSON.stringify({ ...document, activityPresentation: normalizeActivityPresentation(document.activityPresentation) });
}

function unsupportedGraphFocus(): StudioActivityDiagnosticFocusResult {
  return {
    kind: "unsupported",
    announcement: "The Activity Graph editor retained this diagnostic but cannot focus its typed location."
  };
}

function nodeLabel(node: ActivityNode | null, catalog: Map<string, ActivityCatalogItem>) {
  const item = node ? catalog.get(node.activityVersionId) : undefined;
  return item ? getActivityDisplay(item) : node?.activityVersionId ?? "Unknown scope";
}

function supportsActivityGraphAuthoring(activity: ActivityCatalogItem) {
  return supportsActivityNode(createActivityNode(activity, "support-check"), activity);
}

function supportsActivityNode(node: ActivityNode, activity?: ActivityCatalogItem) {
  const slots = getChildSlots(node, activity);
  // Generic and ordered slots each have an existing independent canvas. Multiple graph/BPMN slots
  // still need a projection because their edges/elements belong to the owner structure.
  return slots.length <= 1 || slots.every(slot => slot.mode === "generic" || slot.mode === "sequence");
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}
