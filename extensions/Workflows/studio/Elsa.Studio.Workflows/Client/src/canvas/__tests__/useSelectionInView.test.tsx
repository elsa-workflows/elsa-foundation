import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { useSelectionInView } from "../useSelectionInView";

let resized: () => void;
let height = 600;
let nodeTop = 0;
const fitView = vi.fn(async () => true);
const instance = { fitView, getZoom: () => 0.8 };
const cleanups: Array<() => void> = [];

beforeEach(() => {
  vi.stubGlobal("ResizeObserver", class {
    constructor(callback: () => void) { resized = callback; }
    observe() {}
    disconnect() {}
  });
  vi.stubGlobal("requestAnimationFrame", (callback: () => void) => { callback(); return 0; });
  fitView.mockClear();
  height = 600;
});
afterEach(() => { cleanups.splice(0).forEach(cleanup => cleanup()); vi.unstubAllGlobals(); });

function openCanvas(top: number, selectedNodeId: string | null) {
  nodeTop = top;
  const canvas = document.body.appendChild(document.createElement("div"));
  canvas.innerHTML = '<div class="react-flow__node" data-id="a"></div>';
  canvas.getBoundingClientRect = () => new DOMRect(0, 0, 400, height);
  (canvas.firstChild as HTMLElement).getBoundingClientRect = () => new DOMRect(10, nodeTop, 100, 50);
  const ref = { current: canvas };
  function Probe({ selected }: { selected: string | null }) { useSelectionInView(ref, instance, selected); return null; }
  const root = createRoot(document.createElement("div"));
  flushSync(() => root.render(<Probe selected={selectedNodeId} />));
  cleanups.push(() => { flushSync(() => root.unmount()); canvas.remove(); });
  return (id: string) => flushSync(() => root.render(<Probe selected={id} />));
}
function shrinkTo(next: number) { height = next; resized(); }

it("brings back the selection that a smaller canvas cut off, at the same zoom", () => {
  openCanvas(400, "a");
  shrinkTo(500);
  expect(fitView).not.toHaveBeenCalled();
  // Its upper edge is still in view.
  shrinkTo(403);
  expect(fitView).toHaveBeenCalledWith({ nodes: [{ id: "a" }], minZoom: 0.8, maxZoom: 0.8 });
});

it("brings back an activity whose selection itself made the canvas smaller", () => {
  const select = openCanvas(400, null);
  height = 300;
  select("a");
  resized();
  expect(fitView).toHaveBeenCalledWith({ nodes: [{ id: "a" }], minZoom: 0.8, maxZoom: 0.8 });
});

it("leaves a selection alone that the user had moved out of view", () => {
  openCanvas(900, "a");
  shrinkTo(300);
  expect(fitView).not.toHaveBeenCalled();
});

it("shows the diagram again when a smaller canvas has nothing left of it", () => {
  openCanvas(400, null);
  shrinkTo(300);
  expect(fitView).toHaveBeenCalledWith(expect.not.objectContaining({ nodes: expect.anything() }));
});
