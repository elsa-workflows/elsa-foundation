import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import type { Node, ReactFlowInstance, Viewport, XYPosition } from "@xyflow/react";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { useGraphCanvasInteractions, type GraphCanvasMode } from "../graph-authoring/useGraphCanvasInteractions";
import { placementReserve } from "../graph-authoring/palettePlacement";
import type { WorkflowNodeData } from "../workflowAdapter";
import type { WorkflowEdge } from "../workflow-editor/editorTypes";
import type { ActivityCatalogItem, ActivityNode } from "../workflowTypes";

let root: Root, container: HTMLDivElement;
let current: ReturnType<typeof useGraphCanvasInteractions>;
const placeActivity = vi.fn((_activity: ActivityCatalogItem, _position?: XYPosition) => ({ nodeId: "added" }) as ActivityNode);
const activity = { activityVersionId: "task@1", displayName: "Task" } as unknown as ActivityCatalogItem;
const node = (id: string, position: XYPosition): Node<WorkflowNodeData> => ({ id, position, data: { label: id, sourcePorts: [], childSlots: [] } as unknown as WorkflowNodeData });
const task = node("task", { x: 48, y: 76 });
// React Flow's measurements: a User Task with three outcome rows is taller than the 112px estimate.
const measured = { width: 246, height: 120 };

function Probe({ mode, nodes }: { mode: GraphCanvasMode; nodes: Node<WorkflowNodeData>[] }) {
  current = useGraphCanvasInteractions({ nodes, setNodes: () => {}, edges: [], setEdges: () => {}, mode, scopeKey: "root", canAddActivities: true,
    selectedNodeId: null, catalogByVersion: new Map(), select: () => {}, commitCanvas: () => {}, placeActivity });
  return <div ref={current.canvasRef} />;
}

/** A pane of the given screen size at its viewport; screen and canvas coordinates differ by the viewport. */
function attachInstance(width: number, height: number, viewport: Viewport = { x: 0, y: 0, zoom: 1 }) {
  const setCenter = vi.fn(() => Promise.resolve(true));
  const setViewport = vi.fn(() => Promise.resolve(true));
  vi.spyOn(container.firstElementChild!, "getBoundingClientRect").mockReturnValue({ left: 0, top: 0, right: width, bottom: height, width, height, x: 0, y: 0, toJSON: () => ({}) });
  const instance = {
    screenToFlowPosition: (point: XYPosition) => ({ x: (point.x - viewport.x) / viewport.zoom, y: (point.y - viewport.y) / viewport.zoom }),
    getZoom: () => viewport.zoom,
    getViewport: () => viewport,
    getInternalNode: () => ({ measured }),
    setCenter,
    setViewport
  } as unknown as ReactFlowInstance<Node<WorkflowNodeData>, WorkflowEdge>;
  flushSync(() => current.setReactFlowInstance(instance));
  return { setCenter, setViewport };
}

function renderProbe(mode: GraphCanvasMode, nodes: Node<WorkflowNodeData>[]) {
  flushSync(() => root.render(<Probe mode={mode} nodes={nodes} />));
}

beforeEach(() => {
  placeActivity.mockClear();
  container = document.createElement("div"); document.body.append(container); root = createRoot(container);
  vi.spyOn(window, "requestAnimationFrame").mockImplementation(callback => { callback(0); return 0; });
});
afterEach(() => { flushSync(() => root.unmount()); container.remove(); vi.restoreAllMocks(); });

it("places a flowchart palette click in the next free column inside the pane", () => {
  renderProbe("flowchart", [task]);
  const { setCenter, setViewport } = attachInstance(1400, 600);
  flushSync(() => current.onPaletteClick(activity));
  expect(placeActivity).toHaveBeenCalledWith(activity, { x: 48 + 246 + placementReserve.right + placementReserve.left, y: 76 });
  expect(setCenter).not.toHaveBeenCalled();
  expect(setViewport).not.toHaveBeenCalled();
});

it("pans a full pane just far enough to show the new node", () => {
  renderProbe("flowchart", [task]);
  const { setCenter, setViewport } = attachInstance(400, 260);
  flushSync(() => current.onPaletteClick(activity));
  expect(placeActivity).toHaveBeenCalledWith(activity, { x: 438, y: 76 });
  // The new node's reserved right edge (438 + 246 + 120 = 804) moves to the pane's right edge (400).
  expect(setViewport).toHaveBeenCalledWith({ x: -404, y: 0, zoom: 1 });
  expect(setCenter).not.toHaveBeenCalled();
});

it("pans in canvas units at the current zoom and viewport", () => {
  renderProbe("flowchart", [task]);
  // Zoom 0.5 with the canvas origin 100px right and 50px down: the pane spans canvas x -200..600, y -100..420.
  const { setViewport } = attachInstance(400, 260, { x: 100, y: 50, zoom: 0.5 });
  flushSync(() => current.onPaletteClick(activity));
  expect(placeActivity).toHaveBeenCalledWith(activity, { x: 438, y: 76 });
  // 804 - 600 = 204 canvas units, 102 screen pixels.
  expect(setViewport).toHaveBeenCalledWith({ x: -2, y: 50, zoom: 0.5 });
});

it("centres the new node when the pane is narrower than the node and its labels", () => {
  renderProbe("flowchart", [task]);
  const { setCenter, setViewport } = attachInstance(300, 260);
  flushSync(() => current.onPaletteClick(activity));
  expect(setCenter).toHaveBeenCalledWith(438 + 246 / 2, 76 + 112 / 2, { zoom: 1 });
  expect(setViewport).not.toHaveBeenCalled();
});

it("keeps a panned node clear of the minimap that the overflow will show", () => {
  // A 590px pane can show the designer minimap; it is not shown yet, so the hook predicts its corner.
  renderProbe("flowchart", [node("first", { x: 48, y: 20 }), node("second", { x: 52, y: 250 })]);
  const { setViewport } = attachInstance(590, 400);
  flushSync(() => current.onPaletteClick(activity));
  expect(placeActivity).toHaveBeenCalledWith(activity, { x: 442, y: 250 });
  // The shortest pan (218, 0) would leave the node under the minimap (canvas y 235..385); 151 more lifts it clear.
  expect(setViewport).toHaveBeenCalledWith({ x: -218, y: -151, zoom: 1 });
});

it("keeps an in-pane spot clear of the minimap its node would make show", () => {
  // Zoom 0.5: the 590x400 pane spans 1180x800 canvas units and the graph (498x380) fits it, so no minimap.
  renderProbe("flowchart", [node("first", { x: 48, y: 300 }), node("second", { x: 300, y: 560 })]);
  attachInstance(590, 400, { x: 0, y: 0, zoom: 0.5 });
  flushSync(() => current.onPaletteClick(activity));
  // The next column (690, 560) is in view, but it widens the graph past the pane, and the minimap that
  // then shows (canvas x 750..1150, y 470..770) would cover it. The first free spot clear of it wins.
  expect(placeActivity).toHaveBeenCalledWith(activity, { x: 24, y: 104 });
});

it("keeps a palette node off the canvas's floating panels", () => {
  renderProbe("flowchart", [task, node("second", { x: 24, y: 292 })]);
  // The zoom controls float over the pane's bottom-left corner; React Flow renders them as a panel.
  const controls = document.createElement("div");
  controls.className = "react-flow__panel";
  container.firstElementChild!.append(controls);
  vi.spyOn(controls, "getBoundingClientRect").mockReturnValue({ left: 15, top: 580, right: 41, bottom: 684, width: 26, height: 104, x: 15, y: 580, toJSON: () => ({}) });
  attachInstance(590, 700);
  flushSync(() => current.onPaletteClick(activity));
  // The measured 120px nodes leave the row at 508 free; the controls push it from x 24 to 72.
  expect(placeActivity).toHaveBeenCalledWith(activity, { x: 72, y: 508 });
});

it("leaves sequence placement to the slot", () => {
  renderProbe("sequence", [task]);
  attachInstance(1400, 600);
  flushSync(() => current.onPaletteClick(activity));
  expect(placeActivity).toHaveBeenCalledWith(activity, undefined);
});
