import { describe, expect, it, vi } from "vitest";
import { isConnectEndOverExistingWorkflowNode, resolveConnectEndSource } from "../connectEndHelpers";
import { insertSequenceNodeAfter, rightOf } from "../../editor/editorHelpers";
import "../../__tests__/routeRenderingHelpers"; // Register the shared per-test teardown.

describe("workflows module", () => {
  it("treats a connect-end captured by the source handle as an empty-canvas release when the pointer is over the pane", () => {
    const sourceHandle = document.createElement("div");
    sourceHandle.className = "react-flow__handle";
    const pane = document.createElement("div");
    pane.className = "react-flow__pane";
    const elementFromPoint = Object.getOwnPropertyDescriptor(document, "elementFromPoint");
    Object.defineProperty(document, "elementFromPoint", { configurable: true, value: vi.fn(() => pane) });

    try {
      const event = new MouseEvent("mouseup", { bubbles: true, clientX: 300, clientY: 240 });
      sourceHandle.dispatchEvent(event);

      expect(isConnectEndOverExistingWorkflowNode(event)).toBe(false);
    } finally {
      if (elementFromPoint) Object.defineProperty(document, "elementFromPoint", elementFromPoint);
      else Reflect.deleteProperty(document, "elementFromPoint");
    }
  });

  it("resolves a connect-end source from React Flow connection state when the start ref is empty", () => {
    expect(resolveConnectEndSource(null, {
      fromNode: { id: "write-line-1" },
      fromHandle: { id: "Done" }
    })).toEqual({ nodeId: "write-line-1", handleId: "Done" });
  });

  it.each([["flowchart", 440], ["bpmn", 326]] as const)("places a step added in a %s one layout column to the right", (mode, step) => {
    expect(rightOf({ id: "a", position: { x: 40, y: 10 }, data: {} }, mode)).toEqual({ x: 40 + step, y: 10 });
  });

  it("inserts a picked Sequence activity immediately after the connection source", () => {
    const nodes = [
      { id: "a", position: { x: 40, y: 0 }, data: {} },
      { id: "b", position: { x: 320, y: 0 }, data: {} },
      { id: "c", position: { x: 600, y: 0 }, data: {} }
    ];

    const result = insertSequenceNodeAfter(nodes, "b", {
      id: "new",
      position: { x: 0, y: 0 },
      data: {}
    });

    expect(result.map(node => node.id)).toEqual(["a", "b", "new", "c"]);
    expect(result.map(node => node.position.x)).toEqual([40, 320, 760, 1040]);
    expect(nodes[2].position.x).toBe(600);
  });
});
