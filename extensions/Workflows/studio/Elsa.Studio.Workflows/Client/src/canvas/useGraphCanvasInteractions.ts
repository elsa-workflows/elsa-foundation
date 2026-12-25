import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  addEdge,
  applyEdgeChanges,
  applyNodeChanges,
  reconnectEdge,
  type Connection,
  type Edge,
  type EdgeChange,
  type Node,
  type NodeChange,
  type OnConnectEnd,
  type OnConnectStart,
  type OnMove,
  type OnNodeDrag,
  type OnReconnect,
  type ReactFlowInstance,
  type XYPosition
} from "@xyflow/react";
import type { ActivityCatalogItem, ActivityNode } from "../workflow-model/workflowTypes";
import {
  buildSequenceEdges,
  createActivityNode,
  createWorkflowEdge,
  getActivityDisplay,
  getActivitySourcePorts,
  graphBoundaryCompleteTypeKey,
  getChildSlots,
  type WorkflowNodeData
} from "../workflow-model/workflowAdapter";
import { resolveActivityIcon, resolveActivityIconTone } from "../activities/activityIcons";
import { graphFitViewOptions, useGraphViewport } from "./useGraphViewport";
import { useSelectionInView } from "./useSelectionInView";
import { computeAutoLayout } from "./workflowLayout";
import { activityDragDataType, pointerDragThreshold } from "../editor/constants";
import {
  createNodeId,
  insertSequenceNodeAfter,
  midpointBetween,
  rightOf
} from "../editor/editorHelpers";
import {
  clientPointFromEvent,
  isConnectEndOverExistingWorkflowNode,
  resolveConnectEndSource
} from "./connectEndHelpers";
import type { ConnectMenuState, WorkflowConnectSource, WorkflowEdge } from "../editor/editorTypes";
import type { WorkflowEdgeActions } from "./contexts";
import { decorateWorkflowCanvasElements } from "./workflowAccessibility";

import { emptyGraphElements, graphElementDragDataType, type GraphPaletteElement } from "./graphPaletteElements";
import { choosePalettePlacement, estimatedNodeHeight, type PalettePlacement, type PlacementRect } from "./palettePlacement";
import { defaultNodeWidth } from "./nodeWidth";
import { graphMinimapSize, shouldShowGraphMinimap } from "./graphMinimap";
import { focusFallbacks } from "../shared/focusFallbacks";

/** React Flow's default margin around a Panel such as the MiniMap. */
const reactFlowPanelMargin = 15;

type PaletteDragItem = { kind: "activity"; activity: ActivityCatalogItem } | { kind: "element"; element: GraphPaletteElement };
/** Selection and React Flow's own measurements; a resize sets attributes and so edits the canvas. */
const isReadOnlyNodeChange = (change: NodeChange<Node<WorkflowNodeData>>) =>
  change.type === "select" || (change.type === "dimensions" && !change.resizing && !change.setAttributes);

const paletteDragKey = (item: PaletteDragItem) => item.kind === "activity" ? item.activity.activityVersionId : `element:${item.element.id}`;

export interface CanvasFocusIntent {
  isCurrent(): boolean;
  dispose(): void;
}

/** Newer focus takes precedence over a delayed canvas restoration. */
export function captureCanvasFocusIntent(): CanvasFocusIntent {
  const unmoved = focusFallbacks(document.activeElement);
  let current = true;
  const dispose = () => {
    current = false;
    document.removeEventListener("focusin", laterFocus);
  };
  const laterFocus = (event: FocusEvent) => {
    if (!unmoved.has(event.target)) dispose();
  };
  document.addEventListener("focusin", laterFocus);
  return { isCurrent: () => current && unmoved.has(document.activeElement), dispose };
}

type PendingCanvasFocus = { nodeId: string; intent: CanvasFocusIntent };

/**
 * Shape of the slot currently mirrored on the canvas. `unsupported` is a read-only projection of a
 * structure this host cannot edit; `none` means no slot resolved (leaf activity, or nothing chosen).
 */
export type GraphCanvasMode = "flowchart" | "sequence" | "bpmn" | "unsupported" | "none";

/** A canvas node paired with the ActivityNode it represents in the document. */
export interface GraphCanvasPlacement {
  activityNode: ActivityNode;
  node: Node<WorkflowNodeData>;
}

/**
 * Places an already-positioned node on the canvas — see `stampCanvasNode`. Named so a host can hold it
 * in a ref when its own placement path is constructed before the interaction layer.
 */
export type GraphCanvasStamp = (
  node: Node<WorkflowNodeData>,
  plan?: {
    createdActivities?: ActivityNode[];
    order?(cleared: Node<WorkflowNodeData>[]): Node<WorkflowNodeData>[];
    wire?(nextNodes: Node<WorkflowNodeData>[]): WorkflowEdge[];
  }
) => void;

export interface GraphCanvasCommitOptions {
  /**
   * Activities created on the canvas that are not yet in the document's slot. Hosts must thread these
   * into their `syncCanvasToScope` call or the new node is dropped on the next rebuild.
   */
  createdActivities?: ActivityNode[];
  /** Node ids whose per-node document side-tables (presentation, layout) should be dropped. */
  removedNodeIds?: Iterable<string>;
}

export interface GraphCanvasInteractionsParams {
  nodes: Node<WorkflowNodeData>[];
  edges: WorkflowEdge[];
  setNodes: React.Dispatch<React.SetStateAction<Node<WorkflowNodeData>[]>>;
  setEdges: React.Dispatch<React.SetStateAction<WorkflowEdge[]>>;
  mode: GraphCanvasMode;
  /**
   * Identity of the scope on the canvas. Viewport position is snapshotted per key, so descending into
   * a slot and coming back restores the pan/zoom the user left behind instead of re-fitting.
   */
  scopeKey: string;
  canAddActivities: boolean;
  isOfferedActivity?(activity: ActivityCatalogItem): boolean;
  elements?: readonly GraphPaletteElement[];
  selectedNodeId: string | null;
  catalogByVersion: Map<string, ActivityCatalogItem>;
  select(nodeId: string | null): void;
  /** Applies a canvas transaction to the host's document. */
  commitCanvas(
    nodes: Node<WorkflowNodeData>[],
    edges: WorkflowEdge[],
    options?: GraphCanvasCommitOptions
  ): void;
  /**
   * Routes a palette activity through the host's own document rules — the workflow editor may make it
   * the root or wrap the existing root; the Activity Definition graph always appends to the open slot.
   * Returns the created ActivityNode when one landed on the current canvas, else null.
   */
  placeActivity(activity: ActivityCatalogItem, position?: XYPosition): ActivityNode | null;
  /**
   * Builds the canvas node for an activity placed *directly* on the canvas (edge splice, connect menu),
   * bypassing `placeActivity` because the position and wiring are already decided. Defaults to the
   * catalog-driven `workflowActivity` node; BPMN scopes override it to stamp a bound element.
   */
  createPlacement?(activity: ActivityCatalogItem, position: XYPosition): GraphCanvasPlacement | null;
  /** Defaults to `createWorkflowEdge`; BPMN scopes override it with a plain sequence flow. */
  createEdge?(source: string, target: string, sourceHandle?: string | null, targetHandle?: string | null): WorkflowEdge;
  /** Expands deleted canvas nodes into the document node ids they own (nested children included). */
  resolveRemovedActivityNodeIds?(deleted: Node<WorkflowNodeData>[]): Iterable<string>;
  /** Transient, non-blocking status line. */
  onStatus?(message: string): void;
  /** Fired once per activity actually placed, for host telemetry. */
  onActivityPlaced?(activity: ActivityCatalogItem): void;
}

/**
 * Named so library declaration emit can reference `@xyflow/react` types instead of inferring a
 * non-portable `@xyflow/system` path (TS2742).
 */
export interface GraphCanvasInteractionsResult {
  accessibleNodes: Node<WorkflowNodeData>[];
  accessibleEdges: WorkflowEdge[];
  canvasRef: React.RefObject<HTMLDivElement | null>;
  reactFlowInstance: ReactFlowInstance<Node<WorkflowNodeData>, WorkflowEdge> | null;
  setReactFlowInstance: React.Dispatch<React.SetStateAction<ReactFlowInstance<Node<WorkflowNodeData>, WorkflowEdge> | null>>;
  onMoveEnd: OnMove;
  canCreateActivityFromPort: boolean;
  connectMenu: ConnectMenuState | null;
  setConnectMenu: React.Dispatch<React.SetStateAction<ConnectMenuState | null>>;
  edgeActions: WorkflowEdgeActions;
  queueCanvasNodeFocus(nodeId: string, intent?: CanvasFocusIntent): void;
  stampCanvasNode: GraphCanvasStamp;
  /** Canvas selection is a set; the inspector retains a distinct primary node. */
  selectNodes(nodeIds: string[], primaryNodeId?: string | null): void;
  /** React Flow clicks inspect only nodes still selected after its selection-change event. */
  inspectSelectedNode(nodeId: string): void;
  onNodesChange(changes: NodeChange<Node<WorkflowNodeData>>[]): void;
  onEdgesChange(changes: EdgeChange<WorkflowEdge>[]): void;
  onNodesDelete(deletedNodes: Node<WorkflowNodeData>[]): void;
  onEdgesDelete(deletedEdges: WorkflowEdge[]): void;
  isValidConnection(connection: Connection | Edge): boolean;
  onConnect(connection: Connection): void;
  onConnectStart: OnConnectStart;
  onConnectEnd: OnConnectEnd;
  onReconnect: OnReconnect<WorkflowEdge>;
  commitLayout: OnNodeDrag<Node<WorkflowNodeData>>;
  /** Commits a node's resized width as one canvas transaction (one undo step); a no-op when unchanged. */
  resizeNode(nodeId: string, width: number, startWidth: number): void;
  canAutoLayout: boolean;
  autoLayout(): void;
  onCanvasDragOver(event: React.DragEvent): void;
  onCanvasDragLeave(event: React.DragEvent): void;
  onCanvasDrop(event: React.DragEvent): void;
  openEmptyConnectMenu(anchor?: { clientX: number; clientY: number }): void;
  openAddStepMenu(anchor: { clientX: number; clientY: number }, source?: { nodeId: string; handleId: string }): void;
  openSequenceInsertMenu(index: number, anchor: { clientX: number; clientY: number }): void;
  insertSequenceActivity(activity: ActivityCatalogItem, index: number): void;
  moveSequenceActivity(nodeId: string, boundary: number): void;
  onConnectMenuPick(activity: ActivityCatalogItem): void;
  onConnectMenuPickElement(element: GraphPaletteElement): void;
  onElementClick(element: GraphPaletteElement): void;
  onElementDragStart(event: React.DragEvent<HTMLButtonElement>, element: GraphPaletteElement): void;
  onElementDragEnd(event: React.DragEvent<HTMLButtonElement>, element: GraphPaletteElement): void;
  onElementPointerDown(event: React.PointerEvent<HTMLButtonElement>, element: GraphPaletteElement): void;
  onPaletteClick(activity: ActivityCatalogItem): void;
  onPaletteDragStart(event: React.DragEvent<HTMLButtonElement>, activity: ActivityCatalogItem): void;
  onPaletteDragEnd(event: React.DragEvent<HTMLButtonElement>, activity: ActivityCatalogItem): void;
  onPalettePointerDown(event: React.PointerEvent<HTMLButtonElement>, activity: ActivityCatalogItem): void;
}

/**
 * Every canvas interaction that is a pure function of (nodes, edges, slot mode) and a commit seam:
 * palette drag/drop routing, edge splicing, the connect menu, connect/reconnect, deletes, auto-layout,
 * viewport persistence, and canvas focus management.
 *
 * It deliberately owns no document. Hosts keep their own node/edge state and translate committed
 * transactions into their own envelope, which is what lets the workflow designer and Activity
 * Definition graph authoring share one interaction model instead of two drifting copies.
 */
export function useGraphCanvasInteractions({
  nodes,
  edges,
  setNodes,
  setEdges,
  mode,
  scopeKey,
  canAddActivities,
  isOfferedActivity,
  elements = emptyGraphElements,
  selectedNodeId,
  catalogByVersion,
  select,
  commitCanvas,
  placeActivity,
  createPlacement,
  createEdge,
  resolveRemovedActivityNodeIds,
  onStatus,
  onActivityPlaced
}: GraphCanvasInteractionsParams): GraphCanvasInteractionsResult {
  const [reactFlowInstance, setReactFlowInstance] = useState<ReactFlowInstance<Node<WorkflowNodeData>, WorkflowEdge> | null>(null);
  const [connectMenu, setConnectMenu] = useState<ConnectMenuState | null>(null);
  const [highlightedEdgeId, setHighlightedEdgeId] = useState<string | null>(null);
  const canvasRef = useRef<HTMLDivElement | null>(null);
  const connectSourceRef = useRef<WorkflowConnectSource | null>(null);
  const { onMoveEnd } = useGraphViewport({ nodes, scopeKey, instance: reactFlowInstance });
  useSelectionInView(canvasRef, reactFlowInstance, selectedNodeId);
  const pointerDragRef = useRef<{
    item: PaletteDragItem;
    startX: number;
    startY: number;
    dragging: boolean;
  } | null>(null);
  const nativePaletteDragRef = useRef<{ itemKey: string; handledDrop: boolean } | null>(null);
  const suppressPaletteClickRef = useRef(false);
  const pendingCanvasFocusRef = useRef<PendingCanvasFocus | null>(null);
  const focusObserverRef = useRef<MutationObserver | null>(null);

  const isUnsupported = mode === "unsupported";
  // BPMN shares the free-connection graph editing model with flowcharts; sequence keeps its linear model.
  const isGraphMode = mode === "flowchart" || mode === "bpmn";
  const canCreateActivityFromPort = canAddActivities && !isUnsupported && (isGraphMode || mode === "sequence");

  const edgeFactory = useCallback(
    (source: string, target: string, sourceHandle?: string | null, targetHandle?: string | null) =>
      (createEdge ?? createWorkflowEdge)(source, target, sourceHandle, targetHandle) as WorkflowEdge,
    [createEdge]
  );

  const placementFactory = useCallback((activity: ActivityCatalogItem, position: XYPosition): GraphCanvasPlacement | null => {
    if (isOfferedActivity && !isOfferedActivity(activity)) return null;
    if (createPlacement) return createPlacement(activity, position);
    const activityNode = createActivityNode(activity, createNodeId(activity));
    return {
      activityNode,
      node: {
        id: activityNode.nodeId,
        type: "workflowActivity",
        position,
        selected: true,
        data: {
          label: getActivityDisplay(activity),
          activityVersionId: activity.activityVersionId,
          activityTypeKey: activity.activityTypeKey,
          category: activity.category,
          executionType: activity.executionType,
          icon: resolveActivityIcon(activity),
          iconTone: resolveActivityIconTone(activity),
          childSlots: getChildSlots(activityNode, activity),
          acceptsInbound: String(activity.executionType ?? "").toLowerCase() !== "trigger",
          sourcePorts: getActivitySourcePorts(activityNode, activity)
        }
      }
    };
  }, [createPlacement, isOfferedActivity]);

  const selectedIdsRef = useRef(new Set(selectedNodeId ? [selectedNodeId] : []));
  const pendingSelectionRef = useRef(false);
  const selectionPrimaryRef = useRef(selectedNodeId);
  const selectionScopeRef = useRef(scopeKey);
  const renderedPrimaryRef = useRef(selectedNodeId);
  if (selectionScopeRef.current !== scopeKey || renderedPrimaryRef.current !== selectedNodeId) {
    if (selectionScopeRef.current !== scopeKey || selectionPrimaryRef.current !== selectedNodeId) {
      selectedIdsRef.current = new Set(selectedNodeId ? [selectedNodeId] : []);
      pendingSelectionRef.current = !!selectedNodeId && !nodes.some(node => node.id === selectedNodeId);
    }
    selectionPrimaryRef.current = selectedNodeId;
    renderedPrimaryRef.current = selectedNodeId;
    selectionScopeRef.current = scopeKey;
  }
  const visibleSelectionIds = new Set(nodes.map(node => node.id));
  if ([...selectedIdsRef.current].every(id => visibleSelectionIds.has(id))) pendingSelectionRef.current = false;
  if (!pendingSelectionRef.current) selectedIdsRef.current = new Set([...selectedIdsRef.current].filter(id => visibleSelectionIds.has(id)));
  const selectNodes = useCallback((nodeIds: string[], primaryNodeId: string | null = nodeIds.at(-1) ?? null) => {
    const visible = new Set(nodes.map(node => node.id));
    selectedIdsRef.current = new Set(nodeIds);
    pendingSelectionRef.current = nodeIds.some(id => !visible.has(id));
    const primary = primaryNodeId && selectedIdsRef.current.has(primaryNodeId) ? primaryNodeId : [...selectedIdsRef.current].at(-1) ?? null;
    selectionPrimaryRef.current = primary;
    setNodes(current => current.map(node => ({ ...node, selected: selectedIdsRef.current.has(node.id) })));
    select(primary);
  }, [nodes, select, setNodes]);

  const inspectSelectedNode = useCallback((nodeId: string) => {
    if (!selectedIdsRef.current.has(nodeId)) return;
    selectionPrimaryRef.current = nodeId;
    select(nodeId);
  }, [select]);

  // Rebuilds and inspector edits retain the entire set. An external inspector/navigation selection
  // starts a new set; selecting a primary through this hook does not collapse a canvas gesture.
  useEffect(() => {
    setNodes(current => {
      let changed = false;
      const next = current.map(node => {
        const selected = selectedIdsRef.current.has(node.id);
        if (!!node.selected === selected) return node;
        changed = true;
        return { ...node, selected };
      });
      return changed ? next : current;
    });
  }, [nodes, scopeKey, selectedNodeId, setNodes]);

  const focusCanvasNode = useCallback((nodeId: string) => {
    const element = Array.from(canvasRef.current?.querySelectorAll<HTMLElement>(".react-flow__node, .wf-sequence-step") ?? [])
      .find(candidate => candidate.dataset.id === nodeId);
    if (!element) return false;
    element.focus({ preventScroll: true });
    return document.activeElement === element;
  }, []);

  const clearPendingCanvasFocus = useCallback((expected?: PendingCanvasFocus) => {
    const pending = pendingCanvasFocusRef.current;
    if (expected && pending !== expected) return;
    pending?.intent.dispose();
    pendingCanvasFocusRef.current = null;
    focusObserverRef.current?.disconnect();
    focusObserverRef.current = null;
  }, []);

  const watchCanvasFocus = useCallback((pending: PendingCanvasFocus) => {
    focusObserverRef.current?.disconnect();
    const tryFocus = () => {
      if (pendingCanvasFocusRef.current !== pending) return;
      if (!pending.intent.isCurrent()) { clearPendingCanvasFocus(pending); return; }
      if (focusCanvasNode(pending.nodeId)) clearPendingCanvasFocus(pending);
    };
    // React Flow mounts nodes hidden until measured; retain the original focus intent across those updates.
    const canvas = canvasRef.current;
    if (canvas) {
      const observer = new MutationObserver(tryFocus);
      observer.observe(canvas, { childList: true, subtree: true, attributes: true, attributeFilter: ["style", "tabindex"] });
      focusObserverRef.current = observer;
    }
    window.requestAnimationFrame(tryFocus);
  }, [clearPendingCanvasFocus, focusCanvasNode]);

  const queueCanvasNodeFocus = useCallback((nodeId: string, intent = captureCanvasFocusIntent()) => {
    if (!intent.isCurrent()) { intent.dispose(); return; }
    clearPendingCanvasFocus();
    const pending = { nodeId, intent };
    pendingCanvasFocusRef.current = pending;
    watchCanvasFocus(pending);
  }, [clearPendingCanvasFocus, watchCanvasFocus]);

  useEffect(() => () => clearPendingCanvasFocus(), [clearPendingCanvasFocus]);

  useEffect(() => {
    const pending = pendingCanvasFocusRef.current;
    if (!pending) return;
    if (nodes.some(node => node.id === pending.nodeId)) watchCanvasFocus(pending);
    else clearPendingCanvasFocus(pending);
  }, [clearPendingCanvasFocus, nodes, watchCanvasFocus]);

  /**
   * Places an already-positioned node on the canvas, clearing the previous selection, selecting and
   * focusing the newcomer, and committing it with whatever edge rewiring the caller decided on.
   * `order` reshuffles the node list (sequence insertion); `wire` derives the next edges from the
   * resulting node order. `createdActivities` is what the host must thread into its sync call — a structural
   * element carries none, since it binds no activity.
   */
  const stampCanvasNode = useCallback<GraphCanvasStamp>((node, plan) => {
    const cleared = nodes.map(candidate => candidate.selected ? { ...candidate, selected: false } : candidate);
    const nextNodes = plan?.order ? plan.order(cleared) : [...cleared, node];
    const nextEdges = plan?.wire ? plan.wire(nextNodes) : edges;
    setNodes(nextNodes);
    setEdges(nextEdges);
    select(node.id);
    commitCanvas(nextNodes, nextEdges, { createdActivities: plan?.createdActivities });
    queueCanvasNodeFocus(node.id);
  }, [commitCanvas, edges, nodes, queueCanvasNodeFocus, select, setEdges, setNodes]);

  const placeOnCanvas = useCallback((
    placement: GraphCanvasPlacement,
    plan?: {
      order?(cleared: Node<WorkflowNodeData>[]): Node<WorkflowNodeData>[];
      wire?(nextNodes: Node<WorkflowNodeData>[]): WorkflowEdge[];
    }
  ) => stampCanvasNode(placement.node, { ...plan, createdActivities: [placement.activityNode] }),
  [stampCanvasNode]);

  const toCanvasPosition = useCallback((clientX: number, clientY: number): XYPosition | null => {
    if (!canvasRef.current) return null;

    if (!reactFlowInstance) {
      const canvasRect = canvasRef.current.getBoundingClientRect();
      return { x: clientX - canvasRect.left, y: clientY - canvasRect.top };
    }

    return reactFlowInstance.screenToFlowPosition({ x: clientX, y: clientY });
  }, [reactFlowInstance]);

  const findEdgeUnderCursor = useCallback((clientX: number, clientY: number) => {
    // Optional call to match isConnectEndOverExistingWorkflowNode: hit-testing is a progressive
    // enhancement (edge splicing), never a precondition for the drop itself.
    const element = document.elementFromPoint?.(clientX, clientY) as HTMLElement | null | undefined;
    const edgeElement = element?.closest(".react-flow__edge") as HTMLElement | null;
    return edgeElement?.getAttribute("data-id") ?? null;
  }, []);

  const spliceActivityIntoEdge = useCallback((
    activity: ActivityCatalogItem,
    edge: WorkflowEdge,
    fallbackPosition: XYPosition
  ) => {
    const sourceNode = nodes.find(node => node.id === edge.source);
    const targetNode = nodes.find(node => node.id === edge.target);
    const position = sourceNode && targetNode
      ? midpointBetween(sourceNode, targetNode)
      : sourceNode
        ? rightOf(sourceNode)
        : fallbackPosition;

    const placement = placementFactory(activity, position);
    if (!placement) return;

    placeOnCanvas(placement, {
      wire: () => edges
        .filter(candidate => candidate.id !== edge.id)
        .concat(
          edgeFactory(edge.source, placement.node.id, edge.sourceHandle ?? "Done", undefined),
          edgeFactory(placement.node.id, edge.target, "Done", edge.targetHandle ?? undefined)
        )
    });
    onActivityPlaced?.(activity);
  }, [edgeFactory, edges, nodes, onActivityPlaced, placeOnCanvas, placementFactory]);

  const insertSequenceActivity = useCallback((activity: ActivityCatalogItem, index: number) => {
    if (mode !== "sequence" || !canAddActivities || activity.available === false || !Number.isInteger(index) || index < 0 || index > nodes.length) return;
    if (nativePaletteDragRef.current?.itemKey === activity.activityVersionId) nativePaletteDragRef.current.handledDrop = true;
    pointerDragRef.current = null;
    const placement = placementFactory(activity, { x: 0, y: 0 });
    if (!placement) return;
    stampCanvasNode(placement.node, {
      createdActivities: [placement.activityNode],
      order: current => [...current.slice(0, index), placement.node, ...current.slice(index)],
      wire: current => buildSequenceEdges(current) as WorkflowEdge[]
    });
    onActivityPlaced?.(activity);
  }, [canAddActivities, mode, nodes.length, onActivityPlaced, placementFactory, stampCanvasNode]);

  const tryAddActivityAtClientPoint = useCallback((activity: ActivityCatalogItem, clientX: number, clientY: number) => {
    if (!canAddActivities || activity.available === false || (isOfferedActivity && !isOfferedActivity(activity))) return false;
    if (!canvasRef.current) return false;

    const canvasRect = canvasRef.current.getBoundingClientRect();
    const isOverCanvas =
      clientX >= canvasRect.left &&
      clientX <= canvasRect.right &&
      clientY >= canvasRect.top &&
      clientY <= canvasRect.bottom;

    if (!isOverCanvas) return false;

    if (mode === "sequence") {
      const boundary = document.elementFromPoint?.(clientX, clientY)?.closest<HTMLElement>("[data-sequence-insert-index]");
      if (!boundary || !canvasRef.current.contains(boundary)) return false;
      insertSequenceActivity(activity, Number(boundary.dataset.sequenceInsertIndex));
      return true;
    }

    const position = toCanvasPosition(clientX, clientY);
    if (!position) return false;

    if (isGraphMode) {
      const edgeId = findEdgeUnderCursor(clientX, clientY);
      const edge = edgeId ? edges.find(candidate => candidate.id === edgeId) : undefined;
      if (edge) {
        spliceActivityIntoEdge(activity, edge, position);
        return true;
      }
    }

    placeActivity(activity, position);
    return true;
  }, [canAddActivities, isOfferedActivity, edges, findEdgeUnderCursor, insertSequenceActivity, isGraphMode, mode, placeActivity, spliceActivityIntoEdge, toCanvasPosition]);

  const placeElement = useCallback((element: GraphPaletteElement, position?: XYPosition) => {
    if (!canAddActivities) return false;
    // Re-resolve against the live scope: an old drag cannot stamp an element into a different designer.
    const current = elements.find(candidate => candidate.id === element.id);
    if (!current) return false;
    const node = current.createNode(position ?? { x: 120 + nodes.length % 5 * 220, y: 120 + Math.floor(nodes.length / 5) * 140 });
    // The owner adapter projects its own element payload. No ActivityNode/catalog reference is made.
    stampCanvasNode({ ...node, selected: true } as Node<WorkflowNodeData>);
    return true;
  }, [canAddActivities, elements, nodes.length, stampCanvasNode]);

  const tryAddPaletteItemAtClientPoint = useCallback((item: PaletteDragItem, clientX: number, clientY: number) => {
    if (item.kind === "activity") return tryAddActivityAtClientPoint(item.activity, clientX, clientY);
    const rect = canvasRef.current?.getBoundingClientRect();
    if (!rect || clientX < rect.left || clientX > rect.right || clientY < rect.top || clientY > rect.bottom) return false;
    const position = toCanvasPosition(clientX, clientY);
    return position ? placeElement(item.element, position) : false;
  }, [placeElement, toCanvasPosition, tryAddActivityAtClientPoint]);

  // Pointer-based palette drag. Runs alongside the native HTML5 drag so a palette press that never
  // produces a dragstart (touch, or a browser that suppresses it) still lands an activity.
  useEffect(() => {
    const onPointerMove = (event: PointerEvent) => {
      const drag = pointerDragRef.current;
      if (!drag) return;

      const distance = Math.hypot(event.clientX - drag.startX, event.clientY - drag.startY);
      if (distance >= pointerDragThreshold) drag.dragging = true;
    };

    const onPointerUp = (event: PointerEvent) => {
      const drag = pointerDragRef.current;
      pointerDragRef.current = null;
      if (!drag?.dragging || !canvasRef.current) return;
      if (nativePaletteDragRef.current) return;

      const canvasRect = canvasRef.current.getBoundingClientRect();
      const isOverCanvas =
        event.clientX >= canvasRect.left &&
        event.clientX <= canvasRect.right &&
        event.clientY >= canvasRect.top &&
        event.clientY <= canvasRect.bottom;

      if (!isOverCanvas) return;

      suppressPaletteClickRef.current = true;
      window.setTimeout(() => {
        suppressPaletteClickRef.current = false;
      }, 0);

      tryAddPaletteItemAtClientPoint(drag.item, event.clientX, event.clientY);
    };

    window.addEventListener("pointermove", onPointerMove);
    window.addEventListener("pointerup", onPointerUp);
    const onPointerCancel = () => { pointerDragRef.current = null; };
    window.addEventListener("pointercancel", onPointerCancel);

    return () => {
      window.removeEventListener("pointermove", onPointerMove);
      window.removeEventListener("pointerup", onPointerUp);
      window.removeEventListener("pointercancel", onPointerCancel);
    };
  }, [tryAddPaletteItemAtClientPoint]);

  const startPaletteDrag = (event: React.DragEvent<HTMLButtonElement>, item: PaletteDragItem) => {
    nativePaletteDragRef.current = { itemKey: paletteDragKey(item), handledDrop: false };
    if (item.kind === "activity") {
      event.dataTransfer.setData(activityDragDataType, item.activity.activityVersionId);
      event.dataTransfer.setData("text/plain", item.activity.activityVersionId);
    } else {
      event.dataTransfer.setData(graphElementDragDataType, item.element.id);
    }
    event.dataTransfer.effectAllowed = "copy";
  };

  const endPaletteDrag = (event: React.DragEvent<HTMLButtonElement>, item: PaletteDragItem) => {
    const nativeDrag = nativePaletteDragRef.current;
    nativePaletteDragRef.current = null;
    pointerDragRef.current = null;
    if (nativeDrag?.handledDrop) return;
    if (event.clientX === 0 && event.clientY === 0) return;
    if (!tryAddPaletteItemAtClientPoint(item, event.clientX, event.clientY)) return;

    suppressPaletteClickRef.current = true;
    window.setTimeout(() => { suppressPaletteClickRef.current = false; }, 0);
  };

  const startPalettePointer = (event: React.PointerEvent<HTMLButtonElement>, item: PaletteDragItem) => {
    if (event.button !== 0) return;
    pointerDragRef.current = { item, startX: event.clientX, startY: event.clientY, dragging: false };
  };

  const onPaletteDragStart = (event: React.DragEvent<HTMLButtonElement>, activity: ActivityCatalogItem) => startPaletteDrag(event, { kind: "activity", activity });
  const onPaletteDragEnd = (event: React.DragEvent<HTMLButtonElement>, activity: ActivityCatalogItem) => endPaletteDrag(event, { kind: "activity", activity });
  const onPalettePointerDown = (event: React.PointerEvent<HTMLButtonElement>, activity: ActivityCatalogItem) => startPalettePointer(event, { kind: "activity", activity });
  const onElementDragStart = (event: React.DragEvent<HTMLButtonElement>, element: GraphPaletteElement) => startPaletteDrag(event, { kind: "element", element });
  const onElementDragEnd = (event: React.DragEvent<HTMLButtonElement>, element: GraphPaletteElement) => endPaletteDrag(event, { kind: "element", element });
  const onElementPointerDown = (event: React.PointerEvent<HTMLButtonElement>, element: GraphPaletteElement) => startPalettePointer(event, { kind: "element", element });
  const onElementClick = (element: GraphPaletteElement) => {
    if (!suppressPaletteClickRef.current) placeElement(element);
  };

  // A palette click names no point, so a flowchart picks a free spot clear of every node's badge,
  // toolbar and outcome labels and of the floating zoom controls and minimap, inside the visible pane
  // when one exists, and pans to it otherwise.
  const choosePaletteNodePlacement = (): PalettePlacement | null => {
    if (mode !== "flowchart" || !reactFlowInstance) return null;
    const pane = canvasRef.current?.querySelector<HTMLElement>(".react-flow") ?? canvasRef.current;
    const toFlowRect = (rect: { left: number; top: number; right: number; bottom: number }) => {
      const start = reactFlowInstance.screenToFlowPosition({ x: rect.left, y: rect.top });
      const end = reactFlowInstance.screenToFlowPosition({ x: rect.right, y: rect.bottom });
      return { x: start.x, y: start.y, width: end.x - start.x, height: end.y - start.y };
    };
    const bounds = pane?.getBoundingClientRect();
    const measuredPane = bounds && bounds.width > 0 && bounds.height > 0 ? bounds : null;
    const visible = measuredPane ? toFlowRect(measuredPane) : null;
    const obstacles = Array.from(pane?.querySelectorAll<HTMLElement>(".react-flow__panel") ?? [])
      .map(panel => panel.getBoundingClientRect())
      .filter(rect => rect.width > 0 && rect.height > 0)
      .map(toFlowRect);
    const rects = nodes.map(node => {
      const measured = reactFlowInstance.getInternalNode(node.id)?.measured;
      return {
        x: node.position.x,
        y: node.position.y,
        width: measured?.width ?? node.measured?.width ?? node.width ?? defaultNodeWidth,
        height: measured?.height ?? node.measured?.height ?? node.height ?? estimatedNodeHeight
      };
    });
    // The designer minimap shows in the bottom-right corner once the graph overflows the pane
    // (GraphOverflowMiniMap). While it is hidden, a spot whose node would make it show keeps clear of it.
    const minimap = measuredPane && !pane?.querySelector(".react-flow__minimap")
      ? toFlowRect({
        left: measuredPane.right - reactFlowPanelMargin - graphMinimapSize.width,
        top: measuredPane.bottom - reactFlowPanelMargin - graphMinimapSize.height,
        right: measuredPane.right - reactFlowPanelMargin,
        bottom: measuredPane.bottom - reactFlowPanelMargin
      })
      : null;
    const upcoming = minimap && measuredPane ? (node: PlacementRect) => {
      const graph = [...rects, node].map(rect => ({ position: { x: rect.x, y: rect.y }, width: rect.width, height: rect.height }));
      return shouldShowGraphMinimap(graph, { width: measuredPane.width, height: measuredPane.height }) ? [minimap] : [];
    } : undefined;
    return choosePalettePlacement(rects, { visible, zoom: reactFlowInstance.getZoom(), obstacles, upcoming });
  };

  const onPaletteClick = (activity: ActivityCatalogItem) => {
    if (suppressPaletteClickRef.current) return;
    if (!canAddActivities || activity.available === false || (isOfferedActivity && !isOfferedActivity(activity))) return;
    const placement = choosePaletteNodePlacement();
    const added = placeActivity(activity, placement?.position);
    if (!added) return;
    if (placement && !placement.visible && reactFlowInstance) {
      // Pan just far enough to show the new node, keeping the nodes the user was working on in view;
      // when that is not possible, centre the node itself.
      const { position, pan } = placement;
      const instance = reactFlowInstance;
      window.requestAnimationFrame(() => {
        const viewport = instance.getViewport();
        void (pan
          ? instance.setViewport({ x: viewport.x - pan.x * viewport.zoom, y: viewport.y - pan.y * viewport.zoom, zoom: viewport.zoom })
          : instance.setCenter(position.x + defaultNodeWidth / 2, position.y + estimatedNodeHeight / 2, { zoom: viewport.zoom }));
      });
    }
    queueCanvasNodeFocus(added.nodeId);
  };

  const onCanvasDragOver = (event: React.DragEvent) => {
    if (!canAddActivities) {
      event.dataTransfer.dropEffect = "none";
      return;
    }

    event.preventDefault();
    event.dataTransfer.dropEffect = "copy";
    if (!isGraphMode) return;

    setHighlightedEdgeId(findEdgeUnderCursor(event.clientX, event.clientY));
  };

  const onCanvasDragLeave = (event: React.DragEvent) => {
    if (!canvasRef.current) return;
    const related = event.relatedTarget as globalThis.Node | null;
    if (related && canvasRef.current.contains(related)) return;

    setHighlightedEdgeId(null);
  };

  const onCanvasDrop = (event: React.DragEvent) => {
    event.preventDefault();
    setHighlightedEdgeId(null);

    const elementId = event.dataTransfer.getData(graphElementDragDataType);
    if (elementId) {
      event.stopPropagation();
      if (nativePaletteDragRef.current?.itemKey === `element:${elementId}`) nativePaletteDragRef.current.handledDrop = true;
      const element = elements.find(candidate => candidate.id === elementId);
      if (element) tryAddPaletteItemAtClientPoint({ kind: "element", element }, event.clientX, event.clientY);
      return;
    }

    const activityVersionId = event.dataTransfer.getData(activityDragDataType) || event.dataTransfer.getData("text/plain");
    if (!activityVersionId) return;
    event.stopPropagation();
    if (nativePaletteDragRef.current?.itemKey === activityVersionId) {
      nativePaletteDragRef.current.handledDrop = true;
    }
    if (!canAddActivities) return;

    const activity = catalogByVersion.get(activityVersionId);
    if (!activity) return;

    tryAddActivityAtClientPoint(activity, event.clientX, event.clientY);
  };

  // Opens the "pick any activity" menu for an empty canvas. Works on slot levels too (sequence bodies,
  // ForEach body, Switch cases): the `fromEmpty` branch of `onConnectMenuPick` commits through
  // `commitCanvas`, which writes into whatever slot the host's current scope resolves to. An optional
  // anchor lets the empty-slot picker open the menu next to its own button instead of the canvas centre.
  const openEmptyConnectMenu = (anchor?: { clientX: number; clientY: number }) => {
    if (!canAddActivities) return;

    if (anchor) {
      setConnectMenu({ kind: "fromEmpty", clientX: anchor.clientX, clientY: anchor.clientY });
      return;
    }

    const rect = canvasRef.current?.getBoundingClientRect();
    if (!rect) return;
    setConnectMenu({
      kind: "fromEmpty",
      clientX: rect.left + rect.width / 2,
      clientY: rect.top + rect.height / 2
    });
  };

  // Continue from the given port or the selected node, with the same commit as dragging a new activity off
  // the port; without either, add to the scope.
  const openAddStepMenu = (anchor: { clientX: number; clientY: number }, source?: { nodeId: string; handleId: string }) => {
    const sourceNodeId = source?.nodeId ?? selectedNodeId;
    if (sourceNodeId && canCreateActivityFromPort && nodes.some(node => node.id === sourceNodeId && node.data.activityTypeKey !== graphBoundaryCompleteTypeKey)) {
      setConnectMenu({ kind: "fromPort", sourceNodeId, sourceHandleId: source?.handleId ?? null, ...anchor });
      return;
    }

    openEmptyConnectMenu(anchor);
  };

  const onNodesChange = (changes: NodeChange<Node<WorkflowNodeData>>[]) => {
    // A read-only canvas still keeps React Flow's measurements. Without them every new node object hides the
    // node until it is measured again, and a click in that frame reaches the pane and clears the selection.
    const allowedChanges = isUnsupported ? changes.filter(isReadOnlyNodeChange) : changes;
    if (allowedChanges.length === 0) return;
    const selectionChanges = allowedChanges.filter(change => change.type === "select");
    if (selectionChanges.length > 0) {
      for (const change of selectionChanges) {
        if (change.selected) selectedIdsRef.current.add(change.id);
        else selectedIdsRef.current.delete(change.id);
      }
      pendingSelectionRef.current = false;
      const primary = selectedIdsRef.current.has(selectedNodeId ?? "") ? selectedNodeId :
        [...selectionChanges].reverse().find(change => change.selected)?.id ?? [...selectedIdsRef.current].at(-1) ?? null;
      selectionPrimaryRef.current = primary;
      select(primary);
    }
    setNodes(current => applyNodeChanges(allowedChanges, current).map(node => ({ ...node, selected: selectedIdsRef.current.has(node.id) })));
  };

  const onEdgesChange = (changes: EdgeChange<WorkflowEdge>[]) => {
    if (isUnsupported) return;
    setEdges(current => applyEdgeChanges(changes, current) as WorkflowEdge[]);
  };

  const isValidConnection = (connection: Connection | Edge) => {
    if (!canCreateActivityFromPort) return false;
    if (!connection.source || !connection.target) return false;
    if (nodes.some(node => node.id === connection.source && node.data.activityTypeKey === graphBoundaryCompleteTypeKey)) return false;
    if (connection.source === connection.target) return false;
    if (!isGraphMode) return false;
    return !connection.targetHandle;
  };

  const onConnect = (connection: Connection) => {
    if (!isGraphMode) return;
    if (!isValidConnection(connection)) return;

    const nextEdges = addEdge(
      edgeFactory(connection.source, connection.target, connection.sourceHandle ?? "Done", connection.targetHandle ?? undefined),
      edges
    ) as WorkflowEdge[];
    setEdges(nextEdges);
    commitCanvas(nodes, nextEdges);
  };

  /**
   * Persists node positions after a drag. React Flow settles the drag by calling `updateNodePositions`
   * and `onNodeDragStop` back to back in one synchronous block, so the `nodes` captured by this
   * closure has not re-rendered with the final position yet — the dragged nodes React Flow hands us
   * are the authority. Falls back to the mirror when invoked without them (plain layout commits).
   */
  const commitLayout: OnNodeDrag<Node<WorkflowNodeData>> = (_event, node, draggedNodes) => {
    const dragged = draggedNodes?.length ? draggedNodes : node ? [node] : [];
    if (dragged.length === 0) {
      commitCanvas(nodes, edges);
      return;
    }
    const positions = new Map(dragged.map(dragTarget => [dragTarget.id, dragTarget.position]));
    const nextNodes = nodes.map(current => {
      const position = positions.get(current.id);
      return position ? { ...current, position } : current;
    });
    setNodes(nextNodes);
    commitCanvas(nextNodes, edges);
  };

  const resizeNode = (nodeId: string, width: number, startWidth: number) => {
    // The resizer reports an end for a plain click too; committing that would dirty the draft and add
    // an empty undo step.
    if (Math.round(width) === Math.round(startWidth)) return;
    const nextNodes = nodes.map(current => current.id === nodeId ? { ...current, width: Math.round(width) } : current);
    setNodes(nextNodes);
    commitCanvas(nextNodes, edges);
  };

  const canAutoLayout = !isUnsupported && mode !== "sequence" && nodes.length > 0;
  const autoLayout = useCallback(() => {
    if (isUnsupported || mode === "sequence" || nodes.length === 0) return;
    const positions = computeAutoLayout(nodes, edges, mode === "bpmn" ? "bpmn" : "flowchart");
    const nextNodes = nodes.map(node => {
      const position = positions.get(node.id);
      return position ? { ...node, position } : node;
    });
    setNodes(nextNodes);
    commitCanvas(nextNodes, edges);
    window.requestAnimationFrame(() => reactFlowInstance?.fitView(graphFitViewOptions));
    onStatus?.("Rearranged the canvas.");
  }, [commitCanvas, edges, isUnsupported, mode, nodes, onStatus, reactFlowInstance, setNodes]);

  const onConnectStart: OnConnectStart = (_event, params) => {
    if (!params.nodeId || params.handleType === "target") {
      connectSourceRef.current = null;
      return;
    }

    connectSourceRef.current = { nodeId: params.nodeId, handleId: params.handleId ?? null };
  };

  const onConnectEnd: OnConnectEnd = (event, connectionState) => {
    const source = resolveConnectEndSource(connectSourceRef.current, connectionState);
    connectSourceRef.current = null;
    if (!source || !canCreateActivityFromPort) return;
    if (connectionState.toNode || connectionState.toHandle) return;
    if (isConnectEndOverExistingWorkflowNode(event)) return;

    const point = clientPointFromEvent(event);
    setConnectMenu({
      kind: "fromPort",
      sourceNodeId: source.nodeId,
      sourceHandleId: source.handleId,
      clientX: point.x,
      clientY: point.y
    });
  };

  const onReconnect: OnReconnect<WorkflowEdge> = (oldEdge, newConnection) => {
    if (!isGraphMode) return;
    if (!isValidConnection(newConnection)) return;
    const nextEdges = reconnectEdge(oldEdge, {
      ...newConnection,
      sourceHandle: newConnection.sourceHandle ?? "Done",
      // Connection.targetHandle is string | null; null and undefined are indistinguishable downstream
      // (every consumer checks truthiness), so keep the type-correct null.
      targetHandle: newConnection.targetHandle ?? null
    }, edges, { shouldReplaceId: false }) as WorkflowEdge[];
    setEdges(nextEdges);
    commitCanvas(nodes, nextEdges);
  };

  const onNodesDelete = (deletedNodes: Node<WorkflowNodeData>[]) => {
    if (isUnsupported) return;
    if (deletedNodes.length === 0) return;
    const deletedIds = new Set(deletedNodes.map(node => node.id));
    // Always includes the canvas node ids themselves: per-node side tables (layout above all) are keyed
    // by canvas node id, which in a BPMN scope is the element id rather than the resolved activity id.
    const removedNodeIds = new Set([...deletedIds, ...(resolveRemovedActivityNodeIds?.(deletedNodes) ?? [])]);
    const nextNodes = nodes.filter(node => !deletedIds.has(node.id));
    const nextEdges = mode === "sequence" ? buildSequenceEdges(nextNodes) : edges.filter(edge => !deletedIds.has(edge.source) && !deletedIds.has(edge.target));
    setNodes(nextNodes);
    setEdges(nextEdges);
    if (selectedNodeId && deletedIds.has(selectedNodeId)) {
      const deletedIndex = nodes.findIndex(node => node.id === selectedNodeId);
      const nextFocus = nextNodes[Math.min(Math.max(deletedIndex, 0), nextNodes.length - 1)];
      select(nextFocus?.id ?? null);
      if (nextFocus) queueCanvasNodeFocus(nextFocus.id);
    }
    commitCanvas(nextNodes, nextEdges, { removedNodeIds });
  };

  const onEdgesDelete = (deletedEdges: WorkflowEdge[]) => {
    if (isUnsupported) return;
    if (deletedEdges.length === 0) return;
    const deletedIds = new Set(deletedEdges.map(edge => edge.id));
    const nextEdges = edges.filter(edge => !deletedIds.has(edge.id));
    setEdges(nextEdges);
    commitCanvas(nodes, nextEdges);
    const nextFocus = deletedEdges[0]?.source;
    if (nextFocus) {
      select(nextFocus);
      queueCanvasNodeFocus(nextFocus);
    }
  };

  const deleteEdge = useCallback((edgeId: string) => {
    if (isUnsupported) return;
    const deletedEdge = edges.find(edge => edge.id === edgeId);
    const nextEdges = edges.filter(edge => edge.id !== edgeId);
    setEdges(nextEdges);
    commitCanvas(nodes, nextEdges);
    if (deletedEdge) {
      select(deletedEdge.source);
      queueCanvasNodeFocus(deletedEdge.source);
    }
  }, [commitCanvas, edges, isUnsupported, nodes, queueCanvasNodeFocus, select, setEdges]);

  const requestInsertActivity = useCallback((edgeId: string, clientX: number, clientY: number) => {
    if (!isGraphMode) return;
    setConnectMenu({ kind: "spliceEdge", edgeId, clientX, clientY });
  }, [isGraphMode]);

  const openSequenceInsertMenu = (index: number, anchor: { clientX: number; clientY: number }) => {
    if (mode !== "sequence" || !canAddActivities || !Number.isInteger(index) || index < 0 || index > nodes.length) return;
    setConnectMenu({ kind: "sequenceInsert", index, scopeKey, ...anchor });
  };

  const moveSequenceActivity = (nodeId: string, boundary: number) => {
    if (mode !== "sequence" || !canAddActivities || !Number.isInteger(boundary) || boundary < 0 || boundary > nodes.length) return;
    const from = nodes.findIndex(node => node.id === nodeId);
    if (from < 0 || boundary === from || boundary === from + 1) return;
    const next = [...nodes];
    const [node] = next.splice(from, 1);
    next.splice(boundary > from ? boundary - 1 : boundary, 0, node);
    const nextEdges = buildSequenceEdges(next) as WorkflowEdge[];
    setNodes(next);
    setEdges(nextEdges);
    select(nodeId);
    commitCanvas(next, nextEdges);
    queueCanvasNodeFocus(nodeId);
    onStatus?.(`Moved ${node.data.label} to step ${next.findIndex(item => item.id === nodeId) + 1}.`);
  };

  const onConnectMenuPick = (activity: ActivityCatalogItem) => {
    const menu = connectMenu;
    if (!menu) return;
    setConnectMenu(null);
    if (menu.kind === "sequenceInsert") {
      if (menu.scopeKey === scopeKey) insertSequenceActivity(activity, menu.index);
      return;
    }

    const fallbackPosition = toCanvasPosition(menu.clientX, menu.clientY) ?? { x: 0, y: 0 };

    if (menu.kind === "fromEmpty") {
      const placement = placementFactory(activity, fallbackPosition);
      if (!placement) return;
      placeOnCanvas(placement);
      onActivityPlaced?.(activity);
      return;
    }

    if (menu.kind === "fromPort") {
      const sourceNode = nodes.find(node => node.id === menu.sourceNodeId);
      const position = sourceNode ? rightOf(sourceNode) : fallbackPosition;
      const placement = placementFactory(activity, position);
      if (!placement) return;

      placeOnCanvas(placement, mode === "sequence"
        // A sequence has no authored connections: reorder the nodes and rebuild the implicit chain.
        ? {
            order: cleared => insertSequenceNodeAfter(cleared, menu.sourceNodeId, placement.node),
            wire: nextNodes => buildSequenceEdges(nextNodes) as WorkflowEdge[]
          }
        : {
            wire: () => [...edges, edgeFactory(menu.sourceNodeId, placement.node.id, menu.sourceHandleId ?? "Done")]
          });
      onActivityPlaced?.(activity);
      return;
    }

    const edge = edges.find(candidate => candidate.id === menu.edgeId);
    if (edge) spliceActivityIntoEdge(activity, edge, fallbackPosition);
  };

  const onConnectMenuPickElement = (element: GraphPaletteElement) => {
    const menu = connectMenu;
    if (!menu || menu.kind !== "fromEmpty") return;
    setConnectMenu(null);
    tryAddPaletteItemAtClientPoint({ kind: "element", element }, menu.clientX, menu.clientY);
  };

  const edgeActions = useMemo<WorkflowEdgeActions>(() => ({
    highlightedEdgeId,
    deleteEdge,
    requestInsertActivity
  }), [deleteEdge, highlightedEdgeId, requestInsertActivity]);

  const accessibleCanvas = useMemo(() => decorateWorkflowCanvasElements(nodes, edges), [edges, nodes]);

  return {
    accessibleNodes: accessibleCanvas.nodes,
    accessibleEdges: accessibleCanvas.edges,
    canvasRef,
    reactFlowInstance,
    setReactFlowInstance,
    onMoveEnd,
    canCreateActivityFromPort,
    connectMenu,
    setConnectMenu,
    edgeActions,
    queueCanvasNodeFocus,
    stampCanvasNode,
    selectNodes,
    inspectSelectedNode,
    onNodesChange,
    onEdgesChange,
    onNodesDelete,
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
    onElementClick,
    onElementDragStart,
    onElementDragEnd,
    onElementPointerDown,
    onPaletteClick,
    onPaletteDragStart,
    onPaletteDragEnd,
    onPalettePointerDown
  };
}
