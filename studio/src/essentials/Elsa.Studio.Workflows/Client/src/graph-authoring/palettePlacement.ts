import type { XYPosition } from "@xyflow/react";
import { defaultNodeWidth } from "./nodeWidth";

/** A rectangle in canvas (flow) coordinates. */
export interface PlacementRect {
  x: number;
  y: number;
  width: number;
  height: number;
}

/**
 * Room a node needs beyond its own box, in canvas units at zoom 1: the START badge and the selection
 * toolbar sit above it, the target port sits on its left and the outcome port labels ("Approve",
 * "Unmatched") sit outside its right edge. A palette placement keeps every node's reserved area clear.
 */
export const placementReserve = { top: 52, right: 120, bottom: 24, left: 24 } as const;

/** Height assumed for a node that has not been measured yet (a new palette node). */
export const estimatedNodeHeight = 112;

const scanStep = 24;

export interface PalettePlacementOptions {
  /** The visible pane in canvas coordinates, or null when the pane has no measurable size. */
  visible: PlacementRect | null;
  /** The canvas zoom. */
  zoom?: number;
  /** The new node's size; a palette node is not measured yet. */
  size?: { width: number; height: number };
  /** The canvas's floating panels (zoom controls, minimap) in canvas coordinates. */
  obstacles?: readonly PlacementRect[];
  /**
   * Panels that adding a node with this box would make appear, such as the designer minimap, which
   * shows once the graph overflows the pane. A spot keeps clear of the panels its own node brings.
   */
  upcoming?: (node: PlacementRect) => readonly PlacementRect[];
}

export interface PalettePlacement {
  position: XYPosition;
  /** False when no free spot fits the visible pane and the canvas must pan to show the new node. */
  visible: boolean;
  /**
   * When the canvas must pan: the smallest move, in canvas units, that brings the new node's reserved
   * area into the pane clear of the floating panels. Absent when no such move exists; the canvas then
   * centres the node.
   */
  pan?: XYPosition;
}

function reserved(rect: PlacementRect, top: number = placementReserve.top): PlacementRect {
  return {
    x: rect.x - placementReserve.left,
    y: rect.y - top,
    width: rect.width + placementReserve.left + placementReserve.right,
    height: rect.height + top + placementReserve.bottom
  };
}

function overlaps(a: PlacementRect, b: PlacementRect) {
  return a.x < b.x + b.width && a.x + a.width > b.x && a.y < b.y + b.height && a.y + a.height > b.y;
}

function contains(outer: PlacementRect, inner: PlacementRect) {
  return inner.x >= outer.x && inner.y >= outer.y
    && inner.x + inner.width <= outer.x + outer.width
    && inner.y + inner.height <= outer.y + outer.height;
}

/**
 * The smallest pan, in canvas units, that brings `area` inside `visible` and clear of the floating
 * panels, or null when there is none. Panels keep their place on screen, so in canvas coordinates a
 * pan moves them with the pane. Besides the shortest pan, it tries moving just past each side of
 * each panel, so a node at the pane's edge can sit beside the minimap instead of under it.
 */
export function revealOffset(area: PlacementRect, visible: PlacementRect, obstacles: readonly PlacementRect[]): XYPosition | null {
  // A pan (px, py) keeps the area inside the pane while px and py stay within these ranges.
  const xs: [number, number] = [area.x + area.width - (visible.x + visible.width), area.x - visible.x];
  const ys: [number, number] = [area.y + area.height - (visible.y + visible.height), area.y - visible.y];
  const nearest = ([low, high]: [number, number]) => Math.min(high, Math.max(low, 0));
  const candidates: XYPosition[] = [{ x: nearest(xs), y: nearest(ys) }];
  for (const panel of obstacles) {
    candidates.push(
      { x: nearest([Math.max(xs[0], area.x + area.width - panel.x), xs[1]]), y: nearest(ys) },
      { x: nearest([xs[0], Math.min(xs[1], area.x - (panel.x + panel.width))]), y: nearest(ys) },
      { x: nearest(xs), y: nearest([Math.max(ys[0], area.y + area.height - panel.y), ys[1]]) },
      { x: nearest(xs), y: nearest([ys[0], Math.min(ys[1], area.y - (panel.y + panel.height))]) });
  }
  const inPane = (pan: XYPosition) => pan.x >= xs[0] && pan.x <= xs[1] && pan.y >= ys[0] && pan.y <= ys[1];
  // Half a canvas unit of tolerance: a pan that just touches a panel must not fail on rounding.
  const clear = (pan: XYPosition) => !obstacles.some(panel =>
    overlaps(area, { x: panel.x + pan.x + 0.5, y: panel.y + pan.y + 0.5, width: panel.width - 1, height: panel.height - 1 }));
  const moves = candidates.filter(pan => inPane(pan) && clear(pan));
  return moves.length ? moves.reduce((best, pan) => Math.abs(pan.x) + Math.abs(pan.y) < Math.abs(best.x) + Math.abs(best.y) ? pan : best) : null;
}

/**
 * Where a palette click puts a new node when the user did not choose a point. The new node and
 * everything it reserves (badge, toolbar, port labels) must not overlap another node's reserved
 * area or a floating panel. It prefers the next column to the right of the rightmost node, then the
 * first free spot in reading order inside the visible pane, and only then the next column outside
 * the pane. The new node is selected, so its toolbar shows; the toolbar keeps its screen size, so
 * below zoom 1 the new node's top reserve grows to match.
 */
export function choosePalettePlacement(nodes: readonly PlacementRect[], { visible, zoom = 1, size, obstacles = [], upcoming }: PalettePlacementOptions): PalettePlacement {
  const width = size?.width ?? defaultNodeWidth;
  const height = size?.height ?? estimatedNodeHeight;
  const top = placementReserve.top * Math.max(1, 1 / zoom);
  const occupied = nodes.map(node => reserved(node));
  const area = (position: XYPosition) => reserved({ ...position, width, height }, top);
  const panelsFor = (position: XYPosition) => upcoming ? [...obstacles, ...upcoming({ ...position, width, height })] : obstacles;
  const clearOf = (candidate: PlacementRect, others: readonly PlacementRect[]) => !others.some(other => overlaps(candidate, other));
  const inView = (candidate: PlacementRect) => !visible || contains(visible, candidate);

  let fallback: XYPosition;
  if (!nodes.length) {
    const origin = visible ? { x: visible.x + placementReserve.left + scanStep, y: visible.y + top + scanStep } : { x: 0, y: top };
    fallback = { x: Math.round(origin.x), y: Math.round(origin.y) };
  } else {
    const rightmost = nodes.reduce((best, node) => node.x + node.width > best.x + best.width ? node : best);
    // Nothing to the right of the rightmost node reserves space, so the next column is always free of nodes.
    fallback = { x: Math.round(rightmost.x + rightmost.width + placementReserve.right + placementReserve.left), y: Math.round(rightmost.y) };
  }
  const fallbackArea = area(fallback);
  const fallbackPanels = panelsFor(fallback);
  if (inView(fallbackArea) && clearOf(fallbackArea, fallbackPanels)) return { position: fallback, visible: true };

  if (!visible) return { position: fallback, visible: false };
  const left = visible.x + placementReserve.left;
  const right = visible.x + visible.width - width - placementReserve.right;
  const bottom = visible.y + visible.height - height - placementReserve.bottom;
  for (let y = visible.y + top; y <= bottom; y += scanStep) {
    for (let x = left; x <= right; x += scanStep) {
      const candidate = { x: Math.round(x), y: Math.round(y) };
      const candidateArea = area(candidate);
      if (clearOf(candidateArea, occupied) && clearOf(candidateArea, panelsFor(candidate))) return { position: candidate, visible: true };
    }
  }

  return { position: fallback, visible: false, pan: revealOffset(fallbackArea, visible, fallbackPanels) ?? undefined };
}
