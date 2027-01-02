import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { expect, it, vi } from "vitest";
import { ifActivity, ifNode, leafNode, sequenceActivity, sequenceNode, writeLine } from "../../__tests__/fixtures";
import { getChildSlots } from "../../workflow-model/workflowAdapter";
import { ActivityPalettePanel } from "../ActivityPalettePanel";
import { ConnectMenu } from "../graph";
import { placementPath, type ActivityPlacement, type PlacementDecision } from "../activityPlacement";
import { placementGroups } from "../placementGroups";

const timer = { ...writeLine, activityVersionId: "timer", displayName: "Delay" };
const dispatch = { ...writeLine, activityVersionId: "child", displayName: "Dispatch" };
const groups = [{ category: "Activities", activities: [writeLine, timer, dispatch] }];
const decisions = new Map<string, PlacementDecision>([
  ["timer", { nodeId: "timer", status: "Violation", reason: "Waits for a timer.", answers: [{ key: "partner.test", answer: "Unknown" }] }],
  ["child", { nodeId: "child", status: "Configurable", reason: "Keep wait off.", answers: [{ key: "partner.test", answer: "No" }] }]
]);

it("passes only the owner chain and omits siblings, including the contents of the current slot", () => {
  const branch = ifNode("if", leafNode("private"), leafNode("sibling"));
  const root = sequenceNode("outer", [leafNode("unrelated"), branch]);
  const catalog = new Map([sequenceActivity, ifActivity, writeLine].map(item => [item.activityVersionId, item]));
  const path = placementPath(root, "if", getChildSlots(branch, catalog)[0], catalog);
  expect(path.map(s => s.property)).toEqual(["activities", "then"]);
  expect(JSON.stringify(path)).not.toMatch(/private|sibling|unrelated/);
});

it("filters by a partner fact and never treats unknown or missing evidence as No", () => {
  expect(placementGroups(groups, decisions, "No:partner.test", true)).toEqual([
    { category: "Depends on configuration", activities: [dispatch] }
  ]);
  expect(placementGroups(groups, decisions, "Yes:partner.test", true)).toEqual([]);
});

it("keeps unavailable search results explainable but prevents mouse, keyboard and drag insertion", () => {
  const container = document.createElement("div");
  const root = createRoot(container);
  const add = vi.fn();
  const placement = { decisions, report: { requirements: ["No waits here."], filters: [], decisions: [...decisions.values()] },
    path: [], loading: false, retry: vi.fn() } satisfies ActivityPlacement;
  try {
    flushSync(() => root.render(<ActivityPalettePanel paletteSearch="a" onSearchChange={vi.fn()} groups={groups}
      placement={placement} expandedCategories={new Set()} onToggleCategory={vi.fn()} onActivityClick={add}
      onActivityPointerDown={add} onActivityDragStart={add} onActivityDragEnd={vi.fn()} />));
    const blocked = container.querySelector<HTMLButtonElement>('[aria-disabled="true"]')!;
    expect(blocked.textContent).toContain("Waits for a timer.");
    expect(blocked.draggable).toBe(false);
    blocked.click();
    blocked.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
    blocked.dispatchEvent(new MouseEvent("pointerdown", { bubbles: true }));
    blocked.dispatchEvent(new MouseEvent("dragstart", { bubbles: true }));
    expect(add).not.toHaveBeenCalled();
    container.querySelector<HTMLButtonElement>('[aria-label^="Dispatch,"]')!.click();
    expect(add).toHaveBeenCalledWith(dispatch);
  } finally { flushSync(() => root.unmount()); }
});

it("keeps keyboard focus on the Add step filter for native typeahead and restores the opener on Escape", () => {
  const opener = document.body.appendChild(document.createElement("button"));
  const container = document.body.appendChild(document.createElement("div"));
  const root = createRoot(container);
  const close = vi.fn();
  const placement = { decisions, report: { requirements: [], filters: [{ key: "partner.test", name: "Preview" }],
    decisions: [...decisions.values()] }, path: [], loading: false, retry: vi.fn() } satisfies ActivityPlacement;
  try {
    opener.focus();
    flushSync(() => root.render(<ConnectMenu activities={[timer, dispatch]} placement={placement}
      clientX={0} clientY={0} onPick={vi.fn()} onClose={close} />));
    const filter = container.querySelector("select")!;
    filter.focus();
    filter.value = "No:partner.test";
    flushSync(() => filter.dispatchEvent(new Event("change", { bubbles: true })));
    expect(document.activeElement).toBe(filter);
    expect(container.querySelector('[role="listbox"]')?.textContent).toContain("Dispatch");
    filter.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    expect(close).toHaveBeenCalledOnce();
    expect(document.activeElement).toBe(opener);
  } finally {
    flushSync(() => root.unmount());
    container.remove();
    opener.remove();
  }
});
