import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { getNavigationAreas } from "../app/navigation/areas";
import { getStudioNavigation } from "../app/navigation/studioNavigation";
import { PageSearch } from "../app/shell/PageSearch";

let container: HTMLDivElement;
let root: Root;
let onNavigate: ReturnType<typeof vi.fn<(path: string) => void>>;

beforeEach(() => {
  container = document.createElement("div");
  document.body.append(container);
  root = createRoot(container);
  onNavigate = vi.fn();
  const areas = getNavigationAreas(getStudioNavigation([
    { id: "home", label: "Home", path: "/dashboard", placement: "home" },
    { id: "workflows", label: "Workflows", path: "/workflows/definitions", placement: "build", childDisplay: "views" },
    { id: "definitions", label: "Definitions", path: "/workflows/definitions", parentId: "workflows", order: 10 },
    { id: "tags", label: "Tags", path: "/workflows/tags", parentId: "workflows", order: 20 },
    { id: "pipelines", label: "Pipelines", path: "/pipelines", placement: "operate" },
    { id: "pipeline-runs", label: "Pipeline runs", path: "/pipelines/runs", parentId: "pipelines" },
    { id: "archive", label: "Workflows archive", path: "/archive", placement: "library" },
    { id: "features", label: "Features", path: "/features", placement: "admin", order: 40 }
  ]));
  flushSync(() => root.render(<PageSearch areas={areas} links={[{ label: "Documentation", href: "https://docs.example" }]} onNavigate={onNavigate} />));
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
});

const shortcut = () => flushSync(() => { window.dispatchEvent(new KeyboardEvent("keydown", { key: "k", ctrlKey: true, cancelable: true })); });
const input = () => document.querySelector<HTMLInputElement>('[role="combobox"]');
const options = () => [...document.querySelectorAll('[role="option"]')].map(option => [...option.children].map(part => part.textContent).join(" | "));
const active = () => document.getElementById(input()!.getAttribute("aria-activedescendant")!)?.firstChild?.textContent;
function type(value: string) {
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input(), value);
    input()!.dispatchEvent(new Event("input", { bubbles: true }));
  });
}
const key = (name: string) => flushSync(() => { input()!.dispatchEvent(new KeyboardEvent("keydown", { key: name, bubbles: true, cancelable: true })); });

it("lists every page once with where it is, including the views inside a page", () => {
  shortcut();
  expect(options()).toEqual([
    "Home | Home", "Definitions | Build › Workflows", "Tags | Build › Workflows",
    "Pipelines | Operate", "Pipeline runs | Operate › Pipelines", "Workflows archive | Library",
    "Appearance | Settings › Studio", "Modules | Settings › Administration", "Package feeds | Settings › Administration", "Features | Settings › Administration",
    "Documentation | Help"
  ]);
});

it("puts pages whose name matches before pages that match by where they are", () => {
  shortcut();
  type("WORKFLOWS");
  expect(options()).toEqual(["Workflows archive | Library", "Definitions | Build › Workflows", "Tags | Build › Workflows"]);
});

it("opens the chosen page from the keyboard and closes", () => {
  shortcut();
  type("workflows");
  expect(active()).toBe("Workflows archive");
  key("ArrowUp");
  expect(active()).toBe("Tags");
  key("Enter");
  expect(onNavigate).toHaveBeenCalledWith("/workflows/tags");
  expect(input()).toBeNull();
});

it("says when nothing matches, and then Enter does nothing", () => {
  shortcut();
  type("zzz");
  expect(document.querySelector('[role="dialog"] [role="status"]')?.textContent).toBe('No page matches "zzz".');
  key("Enter");
  expect(onNavigate).not.toHaveBeenCalled();
  expect(input()).not.toBeNull();
});

it("does not open over another dialog", () => {
  const dialog = document.createElement("div");
  dialog.setAttribute("aria-modal", "true");
  document.body.append(dialog);
  shortcut();
  expect(input()).toBeNull();
  dialog.remove();
});

it("renders search icon, area section headers, row icons, and keyboard-hint footer", () => {
  shortcut();
  expect(document.querySelector(".shell-search-input-wrap .shell-search-input-icon")).not.toBeNull();
  expect([...document.querySelectorAll(".shell-search-section")].map(el => el.textContent)).toEqual([
    "Home", "Build", "Operate", "Library", "Settings", "Help"
  ]);
  expect(document.querySelectorAll('[role="option"] .shell-search-option-main > svg').length).toBeGreaterThan(0);
  expect(document.querySelector(".shell-search-footer")?.textContent).toContain("Navigate");
  expect(document.querySelector(".shell-search-footer")?.textContent).toContain("Open");
  expect(document.querySelector(".shell-search-footer")?.textContent).toContain("Close");

  // Typing a query switches from grouped browsing to ranked search results without section headers.
  type("workflows");
  expect(document.querySelectorAll(".shell-search-section")).toHaveLength(0);
});
