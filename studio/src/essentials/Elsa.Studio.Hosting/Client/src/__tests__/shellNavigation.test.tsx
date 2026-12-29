import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { StudioEditorPage, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import { ShellFrame, pageListCollapsedStorageKey } from "../app/shell/ShellFrame";
import { getStudioNavigation } from "../app/navigation/studioNavigation";
import { studioWorkspaceTabRequestedEvent, type StudioNavigationContribution } from "../sdk";

const entries: StudioNavigationContribution[] = [
  { id: "home", label: "Home", path: "/dashboard", placement: "home" },
  { id: "workflows", label: "Workflows", path: "/workflows/definitions", activePathPrefix: "/workflows", placement: "build", childDisplay: "views" },
  { id: "definitions", label: "Definitions", path: "/workflows/definitions", parentId: "workflows" },
  { id: "decisions", label: "Decisions", path: "/decisions", placement: "build" },
  { id: "runs", label: "Runs", path: "/workflows/instances", placement: "operate", order: 10 },
  { id: "tasks", label: "User tasks", path: "/tasks", placement: "operate", order: 20, icon: ({ size }) => <svg data-testid="tasks-icon" width={size} /> }
];

let container: HTMLDivElement;
let root: Root;
let width: number;
let onNavigate: ReturnType<typeof vi.fn<(path: string) => void>>;

beforeEach(() => {
  localStorage.clear();
  width = 1440;
  onNavigate = vi.fn();
  vi.stubGlobal("matchMedia", (query: string) => ({
    get matches() { return width <= Number(/\d+/.exec(query)![0]); },
    addEventListener() {}, removeEventListener() {}
  }));
  container = document.createElement("div");
  document.body.append(container);
  root = createRoot(container);
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
  vi.unstubAllGlobals();
  localStorage.clear();
});

function render(path: string, title = "Studio") {
  flushSync(() => root.render(
    <ShellFrame navigation={getStudioNavigation(entries)} panels={[]} path={path} title={title} accountAction={<button>Account</button>} onNavigate={onNavigate}>
      <input aria-label="Draft" />
    </ShellFrame>
  ));
}

const pages = (area: string) => container.querySelector(`nav.shell-pages[aria-label="${area}"]`);
const area = (label: string) => [...container.querySelectorAll<HTMLElement>('nav[aria-label="Areas"] > *')].find(element => element.textContent === label)!;
const click = (element: HTMLElement) => flushSync(() => element.click());
const key = (name: string) => flushSync(() => { document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: name, bubbles: true, cancelable: true })); });

describe("on a wide screen", () => {
  it("lists only the current area's pages, with the module's icon and one current page", () => {
    render("/tasks", "User tasks");
    expect([...pages("Operate")!.querySelectorAll("a")].map(link => link.textContent)).toEqual(["Runs", "User tasks"]);
    expect(pages("Operate")!.querySelector('[data-testid="tasks-icon"]')).not.toBeNull();
    expect(container.querySelectorAll(".shell-pages")).toHaveLength(1);
    expect([...container.querySelectorAll('[aria-current="page"]')].map(link => link.textContent)).toEqual(["User tasks"]);
    expect(area("Operate").getAttribute("aria-current")).toBe("true");
  });

  it("opens an area at its first page", () => {
    render("/dashboard", "Home");
    click(area("Operate"));
    expect(onNavigate).toHaveBeenCalledWith("/workflows/instances");
  });

  it("shows no page list for an area that is one page", () => {
    render("/dashboard", "Home");
    expect(container.querySelector(".shell-pages")).toBeNull();
    expect(area("Home").getAttribute("aria-current")).toBe("page");
    expect(container.querySelector('[aria-label="Hide page list"]')).toBeNull();
  });

  it("marks a page current while one of its views or detail screens is open", () => {
    render("/workflows/definitions/42");
    expect(pages("Build")!.querySelector('[aria-current="page"]')?.textContent).toBe("Workflows");
  });

  it("remembers a hidden page list, and then opens an area's pages on request", () => {
    render("/tasks");
    click(container.querySelector<HTMLElement>('[aria-label="Hide page list"]')!);
    expect(pages("Operate")).toBeNull();
    expect(localStorage.getItem(pageListCollapsedStorageKey)).toBe("true");
    click(area("Build"));
    expect(onNavigate).not.toHaveBeenCalled();
    expect(pages("Build")).not.toBeNull();
  });
});

describe("pages that open on request", () => {
  beforeEach(() => { width = 390; });

  it("moves focus to the current page, and back to the area on Escape", () => {
    render("/tasks");
    expect(pages("Operate")).toBeNull();
    click(area("Operate"));
    expect(area("Operate").getAttribute("aria-expanded")).toBe("true");
    expect(document.activeElement?.textContent).toBe("User tasks");
    key("Escape");
    expect(pages("Operate")).toBeNull();
    expect(document.activeElement).toBe(area("Operate"));
  });

  it("closes after a page is chosen, on a second press, and when focus leaves", () => {
    render("/tasks");
    click(area("Operate"));
    click(pages("Operate")!.querySelector("a")!);
    expect(onNavigate).toHaveBeenCalledWith("/workflows/instances");
    expect(pages("Operate")).toBeNull();
    click(area("Operate"));
    click(area("Operate"));
    expect(pages("Operate")).toBeNull();
    click(area("Operate"));
    flushSync(() => container.querySelector<HTMLInputElement>("input")!.focus());
    expect(pages("Operate")).toBeNull();
  });

  it("closes when a page opens in a workspace tab", () => {
    const openTab = (event: Event) => event.preventDefault();
    window.addEventListener(studioWorkspaceTabRequestedEvent, openTab);
    try {
      render("/tasks");
      click(area("Build"));
      flushSync(() => { pages("Build")!.querySelector("a")!.dispatchEvent(new MouseEvent("click", { altKey: true, bubbles: true, cancelable: true })); });
      expect(pages("Build")).toBeNull();
      expect(onNavigate).not.toHaveBeenCalled();
    } finally { window.removeEventListener(studioWorkspaceTabRequestedEvent, openTab); }
  });

  it("does not come back after the window was wide in between", () => {
    render("/tasks");
    click(area("Build"));
    width = 1440;
    render("/tasks");
    width = 1000;
    render("/tasks");
    expect(pages("Build")).toBeNull();
  });

  it("opens an area that is one page directly", () => {
    render("/tasks");
    click(area("Home"));
    expect(onNavigate).toHaveBeenCalledWith("/dashboard");
  });
});

it("keeps unsaved work when the screen gets narrower", () => {
  render("/tasks");
  const main = container.querySelector("main")!;
  const field = container.querySelector<HTMLInputElement>("input")!;
  field.value = "Unsaved";
  width = 390;
  render("/tasks");
  expect(container.querySelector("main")).toBe(main);
  expect(container.querySelector("input")).toBe(field);
  expect(field.value).toBe("Unsaved");
});

it("names the area above a page, but does not repeat the name of a page that is the whole area", () => {
  const location = () => container.querySelector(".topbar-area")!.textContent;
  render("/tasks", "User tasks");
  expect(location()).toBe("Operate");
  render("/dashboard", "Home");
  expect(location()).not.toBe("Home");
});

it("auto-collapses the docked page list on StudioEditorPage without overwriting localStorage and renders breadcrumbs inline", () => {
  flushSync(() => root.render(
    <ShellFrame navigation={getStudioNavigation(entries)} panels={[]} path="/workflows/definitions/42" title="Order flow" accountAction={<button>Account</button>} onNavigate={onNavigate}>
      <StudioEditorPage
        title="Order flow"
        subject="workflow"
        breadcrumbs={<StudioShellBreadcrumbs items={[{ href: "/workflows/definitions", label: "Definitions" }]} current="Order flow" />}
        activeView="designer"
        views={[{ id: "designer", label: "Designer", content: <div>Canvas</div> }]}
      />
    </ShellFrame>
  ));

  expect(pages("Build")).toBeNull();
  expect(localStorage.getItem(pageListCollapsedStorageKey)).toBe("false");
  expect(container.querySelector(".topbar a[href='/workflows/definitions']")).toBeNull();
  expect(container.querySelector("main.content nav[aria-label='Breadcrumb'] a[href='/workflows/definitions']")).not.toBeNull();

  // User can still toggle the page list open on demand while in the editor.
  click(container.querySelector<HTMLElement>('[aria-label="Show page list"]')!);
  expect(pages("Build")).not.toBeNull();

  // Navigating away from the editor restores the user's non-editor preference.
  render("/tasks", "User tasks");
  expect(pages("Operate")).not.toBeNull();
});
