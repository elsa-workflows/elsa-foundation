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
 * The smallest pan, in canvas units, that brings `area` inside `visible`, or null when the area is
 * larger than the pane or the move would put it under a floating panel. Panels keep their place on
 * screen, so in canvas coordinates they move with the pan.
 */
function revealOffset(area: PlacementRect, visible: PlacementRect, obstacles: readonly PlacementRect[]): XYPosition | null {
  if (area.width > visible.width || area.height > visible.height) return null;
  const shift = (start: number, length: number, viewStart: number, viewLength: number) =>
    start < viewStart ? start - viewStart : Math.max(0, start + length - (viewStart + viewLength));
  const pan = { x: shift(area.x, area.width, visible.x, visible.width), y: shift(area.y, area.height, visible.y, visible.height) };
  return obstacles.some(obstacle => overlaps(area, { ...obstacle, x: obstacle.x + pan.x, y: obstacle.y + pan.y })) ? null : pan;
}

/**
 * Where a palette click puts a new node when the user did not choose a point. The new node and
 * everything it reserves (badge, toolbar, port labels) must not overlap another node's reserved
 * area or a floating panel. It prefers the next column to the right of the rightmost node, then the
 * first free spot in reading order inside the visible pane, and only then the next column outside
 * the pane. The new node is selected, so its toolbar shows; the toolbar keeps its screen size, so
 * below zoom 1 the new node's top reserve grows to match.
 */
export function choosePalettePlacement(nodes: readonly PlacementRect[], { visible, zoom = 1, size, obstacles = [] }: PalettePlacementOptions): PalettePlacement {
  const width = size?.width ?? defaultNodeWidth;
  const height = size?.height ?? estimatedNodeHeight;
  const top = placementReserve.top * Math.max(1, 1 / zoom);
  const occupied = nodes.map(node => reserved(node));
  const area = (position: XYPosition) => reserved({ ...position, width, height }, top);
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
  if (inView(fallbackArea) && clearOf(fallbackArea, obstacles)) return { position: fallback, visible: true };

  if (!visible) return { position: fallback, visible: false };
  const left = visible.x + placementReserve.left;
  const right = visible.x + visible.width - width - placementReserve.right;
  const bottom = visible.y + visible.height - height - placementReserve.bottom;
  for (let y = visible.y + top; y <= bottom; y += scanStep) {
    for (let x = left; x <= right; x += scanStep) {
      const candidate = { x: Math.round(x), y: Math.round(y) };
      const candidateArea = area(candidate);
      if (clearOf(candidateArea, obstacles) && clearOf(candidateArea, occupied)) return { position: candidate, visible: true };
    }
  }

  return { position: fallback, visible: false, pan: revealOffset(fallbackArea, visible, obstacles) ?? undefined };
}
