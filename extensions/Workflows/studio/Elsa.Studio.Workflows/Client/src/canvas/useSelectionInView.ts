import { useEffect, useRef, type RefObject } from "react";
import type { Node, ReactFlowInstance } from "@xyflow/react";
import { graphFitViewOptions } from "./useGraphViewport";

/**
 * A canvas that becomes smaller, such as above the sheet of a phone, keeps its top left corner. This brings the
 * selection back into view when that pushed it out, and the diagram when none of it is left to see. What the user
 * had moved out of view before stays there.
 */
export function useSelectionInView<TNode extends Node>(canvasRef: RefObject<HTMLElement | null>,
  instance: Pick<ReactFlowInstance<TNode>, "fitView" | "getZoom"> | null, selectedNodeId: string | null) {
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
        const isVisibleIn = (view: DOMRect) => (node: HTMLElement) => {
          const box = node.getBoundingClientRect();
          return box.right > after.left && box.left < after.left + view.width && box.bottom > after.top && box.top < after.top + view.height;
        };
        const wasVisible = isVisibleIn(before), isVisible = isVisibleIn(after);
        before = after;
        const selectedId = selectedNodeIdRef.current;
        const selected = nodes.find(node => node.dataset.id === selectedId);
        const zoom = instance.getZoom();
        if (selected && wasVisible(selected) && !isVisible(selected)) void instance.fitView({ nodes: [{ id: selectedId! }], minZoom: zoom, maxZoom: zoom });
        else if (nodes.some(wasVisible) && !nodes.some(isVisible)) void instance.fitView(graphFitViewOptions);
      });
    });
    observer.observe(canvas);
    return () => { observer.disconnect(); cancelAnimationFrame(frame); };
  }, [canvasRef, instance]);
}
