import type { Step } from "./module";
import { sequence, presentation, width, type Item } from "./diagramModel";

export type Placement = {
  id: string;
  kind: "start" | "lane" | "activity";
  title: string;
  step?: Step;
  x: number;
  y: number;
  width: number;
};
export type Link = { source: string; target: string; join: boolean };

// Compute lane widths bottom-up, then place each row under its parent. Only continuing
// paths feed the next row. Independent definitions never have an edge between them.
export function layout(trees: Step[], recorded: boolean) {
  const nodes: Placement[] = [];
  const links: Link[] = [];
  const cardWidth = recorded ? 196 : 230;
  const pitch = cardWidth + 26;
  const gap = 30;
  const row = recorded ? 122 : 94;
  function place(
    kind: Placement["kind"],
    title: string,
    step: Step | undefined,
    center: number,
    y: number,
    incoming: string[],
    join = false,
  ) {
    const id = "step-" + nodes.length;
    const nodeWidth = kind === "activity" ? cardWidth : Math.min(cardWidth, Math.max(60, title.length * 8 + 32));
    nodes.push({ id, kind, title, step, x: center - nodeWidth / 2, y, width: nodeWidth });
    for (const source of incoming) links.push({ source, target: id, join });
    return id;
  }
  function stack(items: Item[], center: number, y: number, tails: string[]) {
    let join = false;
    for (const item of items) {
      const { step, lanes, columns, ends } = item;
      const id = place("activity", presentation(step).title, step, center, y, tails, join);
      y += row;
      tails = ends ? [] : [id];
      join = false;
      if (!lanes.length) continue;
      let left = center - (columns * pitch) / 2;
      const top = y + 6;
      tails = [];
      for (const lane of lanes) {
        const size = width(lane.items) * pitch;
        const x = left + size / 2;
        left += size;
        const label = place("lane", lane.title, lane.step, x, top, [id]);
        const branch = stack(lane.items, x, top + 24 + gap, [label]);
        y = Math.max(y, branch.y);
        if (!ends && !(step.kind === "loop" && lane.title === "Body")) tails.push(...branch.tails);
      }
      join = true;
      y += 12;
    }
    return { tails, y };
  }
  const definitions = !recorded && trees.length === 1 && trees[0].kind === "collection" ? trees[0].children : trees;
  const groups = recorded
    ? [{ root: undefined, items: sequence(trees, true) }]
    : definitions.map((tree) => ({
        root: tree.kind === "block" ? tree : undefined,
        items: sequence([tree], false),
      }));
  let left = 0;
  for (const { root, items } of groups) {
    const span = width(items) * pitch;
    const center = left + span / 2;
    const title = groups.length > 1 ? root?.label || "Start" : "Start";
    const start = place("start", title, root, center, 0, []);
    stack(items, center, 60, [start]);
    left += span + 40;
  }
  return { nodes, links };
}
