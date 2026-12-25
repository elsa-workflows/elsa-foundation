import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { ContextMenu } from "../ContextMenu";
import type { OverflowMenuItem } from "../types";

let host: HTMLElement, opener: HTMLButtonElement, root: Root;
const log: string[] = [];
const item = (id: string, more: Partial<OverflowMenuItem> = {}): OverflowMenuItem => ({ id, label: id, onSelect: () => log.push(id), ...more });
const items = [item("Add", { disabled: true }), item("Copy", { shortcut: "Mod+C" }), { type: "separator" as const }, item("Delete")];

beforeEach(() => {
  log.length = 0;
  host = document.body.appendChild(document.createElement("div"));
  opener = document.body.appendChild(document.createElement("button"));
  opener.focus();
  vi.spyOn(HTMLElement.prototype, "getBoundingClientRect").mockReturnValue(new DOMRect(10, 10, 1, 1));
  root = createRoot(host);
  flushSync(() => root.render(<ContextMenu at={{ x: 10, y: 10 }} label="Activity actions" items={items} onClose={() => log.push("closed")} />));
});
afterEach(() => { flushSync(() => root.unmount()); host.remove(); opener.remove(); vi.restoreAllMocks(); });

const press = (key: string) => flushSync(() => { document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true })); });

it("starts at the first action that can run and skips the rest with the arrows", () => {
  expect(document.activeElement?.textContent).toContain("Copy");
  press("ArrowDown");
  expect(document.activeElement?.textContent).toBe("Delete");
  press("ArrowDown");
  expect(document.activeElement?.textContent).toContain("Copy");
});

it("takes the focus at once when it belongs to an element", () => {
  flushSync(() => root.render(null));
  opener.focus();
  flushSync(() => root.render(<ContextMenu at={opener} label="All tabs" items={items} onClose={() => {}} />));
  expect(document.activeElement?.textContent).toContain("Copy");
});

it("opens below the element that it belongs to", () => {
  flushSync(() => root.render(null));
  flushSync(() => root.render(<ContextMenu at={opener} label="All tabs" items={items} onClose={() => {}} />));
  // The opener ends at 11, and the usual gap follows.
  expect(document.querySelector<HTMLElement>(".studio-overflow-menu-popover")?.style.top).toBe("17px");
});

it("closes with Escape too when no action can run", () => {
  flushSync(() => root.render(null));
  flushSync(() => root.render(<ContextMenu at={{ x: 10, y: 10 }} label="Canvas actions" items={[items[0]]} onClose={() => log.push("closed")} />));
  press("Escape");
  expect(log).toEqual(["closed"]);
});

it.each(["Escape", "Tab"])("closes with %s and gives the focus back", key => {
  press(key);
  expect(log).toEqual(["closed"]);
  expect(document.activeElement).toBe(opener);
});

it("closes before the chosen action runs, so the action has the last word on the focus", () => {
  flushSync(() => (document.activeElement as HTMLElement).click());
  expect(log).toEqual(["closed", "Copy"]);
});
