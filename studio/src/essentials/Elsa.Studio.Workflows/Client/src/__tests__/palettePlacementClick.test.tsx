import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import type { Node, ReactFlowInstance, XYPosition } from "@xyflow/react";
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
const task: Node<WorkflowNodeData> = { id: "task", position: { x: 48, y: 76 }, width: 246, height: 120, data: { label: "task", sourcePorts: [], childSlots: [] } as unknown as WorkflowNodeData };

function Probe({ mode, nodes }: { mode: GraphCanvasMode; nodes: Node<WorkflowNodeData>[] }) {
  current = useGraphCanvasInteractions({ nodes, setNodes: () => {}, edges: [], setEdges: () => {}, mode, scopeKey: "root", canAddActivities: true,
    selectedNodeId: null, catalogByVersion: new Map(), select: () => {}, commitCanvas: () => {}, placeActivity });
  return <div ref={current.canvasRef} />;
}

/** A pane of the given screen size at zoom 1 whose flow origin is its top-left corner. */
function attachInstance(width: number, height: number) {
  const setCenter = vi.fn(() => Promise.resolve(true));
  vi.spyOn(container.firstElementChild!, "getBoundingClientRect").mockReturnValue({ left: 0, top: 0, right: width, bottom: height, width, height, x: 0, y: 0, toJSON: () => ({}) });
  const instance = { screenToFlowPosition: (point: XYPosition) => point, getZoom: () => 1, getInternalNode: () => undefined, setCenter } as unknown as ReactFlowInstance<Node<WorkflowNodeData>, WorkflowEdge>;
  flushSync(() => current.setReactFlowInstance(instance));
  return setCenter;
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
  const setCenter = attachInstance(1400, 600);
  flushSync(() => current.onPaletteClick(activity));
  expect(placeActivity).toHaveBeenCalledWith(activity, { x: 48 + 246 + placementReserve.right + placementReserve.left, y: 76 });
  expect(setCenter).not.toHaveBeenCalled();
});

it("pans to a palette node that only fits outside a full pane", () => {
  renderProbe("flowchart", [task]);
  const setCenter = attachInstance(400, 260);
  flushSync(() => current.onPaletteClick(activity));
  const position = placeActivity.mock.calls[0][1]!;
  expect(position.x).toBeGreaterThan(400);
  expect(setCenter).toHaveBeenCalledTimes(1);
});

it("keeps a palette node off the canvas's floating panels", () => {
  renderProbe("flowchart", [task, { ...task, id: "second", position: { x: 24, y: 292 } }]);
  // The zoom controls float over the pane's bottom-left corner; React Flow renders them as a panel.
  const controls = document.createElement("div");
  controls.className = "react-flow__panel";
  container.firstElementChild!.append(controls);
  vi.spyOn(controls, "getBoundingClientRect").mockReturnValue({ left: 15, top: 580, right: 41, bottom: 684, width: 26, height: 104, x: 15, y: 580, toJSON: () => ({}) });
  attachInstance(590, 700);
  flushSync(() => current.onPaletteClick(activity));
  // Without the panel this spot is (24, 508); the node's reserved left edge now clears the controls.
  expect(placeActivity).toHaveBeenCalledWith(activity, { x: 72, y: 508 });
});

it("leaves sequence placement to the slot", () => {
  renderProbe("sequence", [task]);
  attachInstance(1400, 600);
  flushSync(() => current.onPaletteClick(activity));
  expect(placeActivity).toHaveBeenCalledWith(activity, undefined);
});
