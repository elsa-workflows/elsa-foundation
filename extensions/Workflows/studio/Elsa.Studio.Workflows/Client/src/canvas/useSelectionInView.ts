import { useEffect, useRef, type RefObject } from "react";
import type { Node, ReactFlowInstance } from "@xyflow/react";
import { graphFitViewOptions } from "./useGraphViewport";

type CanvasInstance<TNode extends Node> = Pick<ReactFlowInstance<TNode>, "fitView" | "getZoom">;

function showNode<TNode extends Node>(instance: CanvasInstance<TNode>, id: string) {
  const zoom = instance.getZoom();
  void instance.fitView({ nodes: [{ id }], minZoom: zoom, maxZoom: zoom });
}

/**
 * Shows a node on a canvas that can still be opening, or becoming smaller above the sheet of a phone. A node that isn't
 * on the canvas, such as the container it shows, changes nothing.
 */
export function showNodeWhenSettled<TNode extends Node>(canvas: HTMLElement, instance: CanvasInstance<TNode> & Pick<ReactFlowInstance<TNode>, "getNode">, id: string) {
  // A canvas that the user left again never gets a size.
  const deadline = performance.now() + 1000;
  let previous = "";
  const check = () => {
    const { width, height } = canvas.getBoundingClientRect();
    const size = `${width}x${height}`;
    if (width && height && size === previous) {
      if (instance.getNode(id)) showNode(instance, id);
    } else if (performance.now() < deadline) {
      previous = size;
      requestAnimationFrame(check);
    }
  };
  requestAnimationFrame(check);
}

/**
 * A canvas that becomes smaller, such as above the sheet of a phone, keeps its top left corner. This brings the
 * selection back into view when that cut something off it, and the diagram when none of it is left to see. What the user
 * had moved out of view before stays there.
 */
export function useSelectionInView<TNode extends Node>(canvasRef: RefObject<HTMLElement | null>,
  instance: CanvasInstance<TNode> | null, selectedNodeId: string | null) {
  // One observer across selections: a tap on a phone selects an activity and makes the canvas smaller at once.
  const selectedNodeIdRef = useRef(selectedNodeId);
  selectedNodeIdRef.current = selectedNodeId;
  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas || !instance) return;
    let before = canvas.getBoundingClientRect();
    let frame = 0;
    const observer = new ResizeObserver(() => {
      cancelAnimationFrame(frame);
      // React Flow measures the canvas in an observer of its own first.
      frame = requestAnimationFrame(() => {
        const after = canvas.getBoundingClientRect();
        const nodes = [...canvas.querySelectorAll<HTMLElement>(".react-flow__node")];
        const visibleAreaIn = (view: DOMRect) => (node: HTMLElement) => {
          const box = node.getBoundingClientRect();
          return Math.max(0, Math.min(box.right, after.left + view.width) - Math.max(box.left, after.left))
            * Math.max(0, Math.min(box.bottom, after.top + view.height) - Math.max(box.top, after.top));
        };
        const areaBefore = visibleAreaIn(before), areaNow = visibleAreaIn(after);
        before = after;
        const selectedId = selectedNodeIdRef.current;
        const selected = nodes.find(node => node.dataset.id === selectedId);
        if (selected && areaNow(selected) < areaBefore(selected)) showNode(instance, selectedId!);
        else if (nodes.some(areaBefore) && !nodes.some(areaNow)) void instance.fitView(graphFitViewOptions);
      });
    });
    observer.observe(canvas);
    return () => { observer.disconnect(); cancelAnimationFrame(frame); };
  }, [canvasRef, instance]);
}
