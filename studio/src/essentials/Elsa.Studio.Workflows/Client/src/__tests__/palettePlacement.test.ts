import { describe, expect, it } from "vitest";
import { choosePalettePlacement, estimatedNodeHeight, placementReserve, revealOffset, type PlacementRect } from "../graph-authoring/palettePlacement";
import { defaultNodeWidth } from "../graph-authoring/nodeWidth";

const reservedArea = (rect: PlacementRect): PlacementRect => ({
  x: rect.x - placementReserve.left,
  y: rect.y - placementReserve.top,
  width: rect.width + placementReserve.left + placementReserve.right,
  height: rect.height + placementReserve.top + placementReserve.bottom
});
const overlaps = (a: PlacementRect, b: PlacementRect) => a.x < b.x + b.width && a.x + a.width > b.x && a.y < b.y + b.height && a.y + a.height > b.y;
const inside = (outer: PlacementRect, inner: PlacementRect) =>
  inner.x >= outer.x && inner.y >= outer.y && inner.x + inner.width <= outer.x + outer.width && inner.y + inner.height <= outer.y + outer.height;
const newNode = (position: { x: number; y: number }): PlacementRect => ({ ...position, width: defaultNodeWidth, height: estimatedNodeHeight });

describe("choosePalettePlacement", () => {
  // The #3847 review: a 590px pane at zoom 1, a User Task with three outcome labels on its right.
  const pane = { x: 0, y: 0, width: 590, height: 630 };
  const task = { x: 48, y: 76, width: 246, height: 120 };

  it("keeps the first node's START badge and toolbar inside the pane", () => {
    const placement = choosePalettePlacement([], { visible: pane });
    expect(placement.visible).toBe(true);
    expect(placement.position.y - placementReserve.top).toBeGreaterThanOrEqual(pane.y);
    expect(placement.position.x - placementReserve.left).toBeGreaterThanOrEqual(pane.x);
  });

  it("does not put the next node on another node's outcome labels", () => {
    const placement = choosePalettePlacement([task], { visible: pane });
    expect(placement.visible).toBe(true);
    expect(overlaps(reservedArea(newNode(placement.position)), reservedArea(task))).toBe(false);
    expect(inside(pane, reservedArea(newNode(placement.position)))).toBe(true);
  });

  it("prefers the next column when it fits the pane", () => {
    const placement = choosePalettePlacement([task], { visible: { x: 0, y: 0, width: 1400, height: 600 } });
    expect(placement.position).toEqual({ x: task.x + task.width + placementReserve.right + placementReserve.left, y: task.y });
  });

  it("pans just far enough to show the next column when the pane is full", () => {
    const placement = choosePalettePlacement([task], { visible: { x: 0, y: 0, width: 400, height: 260 } });
    expect(placement.visible).toBe(false);
    expect(overlaps(reservedArea(newNode(placement.position)), reservedArea(task))).toBe(false);
    // The node's reserved right edge (438 + 246 + 120 = 804) meets the pane's right edge.
    expect(placement).toEqual({ position: { x: 438, y: 76 }, visible: false, pan: { x: 404, y: 0 } });
  });

  it("centres instead of panning the node under a floating panel or when the pane is too small", () => {
    const minimap = { x: 250, y: 150, width: 150, height: 110 };
    expect(choosePalettePlacement([task], { visible: { x: 0, y: 0, width: 400, height: 260 }, obstacles: [minimap] }).pan).toBeUndefined();
    expect(choosePalettePlacement([task], { visible: { x: 0, y: 0, width: 300, height: 260 } }).pan).toBeUndefined();
  });

  it("pans a little further so the new node sits above the minimap", () => {
    // Two stacked nodes fill a 400x400 pane; the second reaches furthest right, so the new node goes
    // to its right at y 250, which the shortest pan would leave under the bottom-right minimap.
    const stacked = [{ x: 48, y: 20, width: 246, height: 120 }, { x: 52, y: 250, width: 246, height: 120 }];
    const minimap = { x: 185, y: 235, width: 200, height: 150 };
    const placement = choosePalettePlacement(stacked, { visible: { x: 0, y: 0, width: 400, height: 400 }, upcoming: () => [minimap] });
    expect(placement.position).toEqual({ x: 442, y: 250 });
    // 408 brings its reserved right edge (808) to the pane edge; 151 lifts its reserved bottom (386) above the minimap.
    expect(placement.pan).toEqual({ x: 408, y: 151 });
  });

  it("keeps each spot clear of the panels its own node would bring", () => {
    const tall = { x: 0, y: 0, width: 590, height: 700 };
    const nodes = [task, { x: 24, y: 292, width: 246, height: 120 }];
    const minimap = { x: 375, y: 535, width: 200, height: 150 };
    // Only a node from y 500 down would make the minimap show: the free spots in the pane are all
    // that low and reach it, so the node goes to the next column, where the minimap stays hidden.
    const seen: PlacementRect[] = [];
    const placement = choosePalettePlacement(nodes, { visible: tall, upcoming: node => { seen.push(node); return node.y >= 500 ? [minimap] : []; } });
    expect(placement).toEqual({ position: { x: 438, y: 76 }, visible: false, pan: { x: 214, y: 0 } });
    expect(seen).toContainEqual({ x: 24, y: 508, width: defaultNodeWidth, height: estimatedNodeHeight });
    // Without that panel the first free spot in the pane wins.
    expect(choosePalettePlacement(nodes, { visible: tall, upcoming: () => [] })).toEqual({ position: { x: 24, y: 508 }, visible: true });
  });

  it("keeps the screen-size toolbar inside the pane when zoomed out", () => {
    // A 590x630 screen pane at zoom 0.5 spans 1180x1260 canvas units.
    const zoom = 0.5;
    const placement = choosePalettePlacement([], { visible: { x: 0, y: 0, width: 1180, height: 1260 }, zoom });
    // The screen distance from the pane top to the node must cover the toolbar's screen-size reserve.
    expect(placement.position.y * zoom).toBeGreaterThanOrEqual(placementReserve.top);
  });

  it("keeps a zoomed-out node's toolbar off the node above it", () => {
    // At zoom 0.5 the next column does not fit, so the new node goes in a row below the task.
    const zoom = 0.5;
    const placement = choosePalettePlacement([task], { visible: { x: 0, y: 0, width: 700, height: 1000 }, zoom });
    expect(placement.visible).toBe(true);
    // Screen pixels between the task's bottom edge and the new node's top edge hold the toolbar.
    expect((placement.position.y - (task.y + task.height)) * zoom).toBeGreaterThanOrEqual(placementReserve.top);
  });

  it("keeps a placement inside the pane clear of the floating zoom controls", () => {
    // Two stacked nodes fill the top of a 590x700 pane, so the scan reaches the bottom-left corner,
    // where the zoom controls float.
    const tall = { x: 0, y: 0, width: 590, height: 700 };
    const nodes = [task, { x: 24, y: 292, width: 246, height: 120 }];
    const controls = { x: 15, y: 580, width: 26, height: 104 };
    expect(choosePalettePlacement(nodes, { visible: tall }).position).toEqual({ x: 24, y: 508 });
    const placement = choosePalettePlacement(nodes, { visible: tall, obstacles: [controls] });
    expect(placement).toEqual({ position: { x: 72, y: 508 }, visible: true });
    expect(overlaps(reservedArea(newNode(placement.position)), controls)).toBe(false);
  });

  it("pans when the only spot left in the pane is under a floating panel", () => {
    const small = { x: 0, y: 0, width: 400, height: 260 };
    const placement = choosePalettePlacement([], { visible: small, obstacles: [small] });
    expect(placement.visible).toBe(false);
  });

  it("measures the visible pane in canvas coordinates", () => {
    const panned = { x: -300, y: 200, width: 590, height: 630 };
    const placement = choosePalettePlacement([], { visible: panned });
    expect(inside(panned, reservedArea(newNode(placement.position)))).toBe(true);
  });
});

describe("revealOffset", () => {
  // Panels keep their place on screen, so a pan (px, py) moves them to panel + pan in canvas units.
  const pane = { x: 0, y: 0, width: 400, height: 400 };
  const box = { width: 100, height: 100 };

  it("takes the smallest of several pans that clear a panel", () => {
    // The shortest pan (200, 0) leaves the node under a panel on the pane's right edge. Moving past its
    // left side costs 250; moving below or above it costs 300.
    const area = { x: 500, y: 100, ...box };
    expect(revealOffset(area, pane, [{ x: 350, y: 100, width: 50, height: 100 }])).toEqual({ x: 250, y: 0 });
  });

  it("moves the node right of a panel on the pane's left edge", () => {
    expect(revealOffset({ x: -300, y: 100, ...box }, pane, [{ x: 0, y: 0, width: 100, height: 400 }])).toEqual({ x: -400, y: 0 });
  });

  it("moves the node left of a panel on the pane's right edge", () => {
    expect(revealOffset({ x: 500, y: 100, ...box }, pane, [{ x: 300, y: 0, width: 100, height: 400 }])).toEqual({ x: 300, y: 0 });
  });

  it("moves the node below a panel on the pane's top edge", () => {
    expect(revealOffset({ x: 100, y: -300, ...box }, pane, [{ x: 0, y: 0, width: 400, height: 100 }])).toEqual({ x: 0, y: -400 });
  });

  it("accepts a node that just touches a panel despite rounding", () => {
    // 0.1 + 0.2 is 0.30000000000000004, so the panel's right edge passes the node's left edge (0.3) by 4e-17.
    expect(revealOffset({ x: 0.3, y: 0, ...box }, pane, [{ x: 0, y: 0, width: 0.1 + 0.2, height: 400 }])).toEqual({ x: 0, y: 0 });
  });

  it("gives up when the node is larger than the pane or no move clears the panels", () => {
    expect(revealOffset({ x: 500, y: 100, width: 500, height: 100 }, pane, [])).toBeNull();
    expect(revealOffset({ x: 500, y: 100, ...box }, pane, [pane])).toBeNull();
  });
});
