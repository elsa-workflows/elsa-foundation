import React, { createRef, useRef } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioEditorPage, type StudioEditorPageProps } from "../EditorPage";
import { StudioEditorWorkspace, type StudioEditorWorkspaceHandle } from "../EditorWorkspace";

let unmount: (() => void) | null = null;
afterEach(() => { unmount?.(); unmount = null; vi.unstubAllGlobals(); localStorage.clear(); });

function mount(content: React.ReactNode) {
  const host = document.body.appendChild(document.createElement("div"));
  const root = createRoot(host);
  unmount = () => { flushSync(() => root.unmount()); host.remove(); };
  const update = (next: React.ReactNode) => flushSync(() => root.render(next));
  update(content);
  return { host, update };
}
const page = (props: Partial<StudioEditorPageProps>) => <StudioEditorPage title="Purchase" subject="form" activeView="designer"
  views={[{ id: "designer", label: "Designer", content: <input aria-label="Name" /> }, { id: "source", label: "Source", content: <p>Source text</p> }]} {...props} />;
const button = (host: HTMLElement, name: string) => [...host.querySelectorAll("button")].find(item => (item.getAttribute("aria-label") ?? item.textContent) === name)!;
const frame = () => new Promise(resolve => requestAnimationFrame(resolve));

describe("StudioEditorPage", () => {
  it("opens the list of issues instead of running the primary action", async () => {
    const onAction = vi.fn(), onSelect = vi.fn();
    const primaryAction = { label: "Publish", busyLabel: "Publishing…", busy: false, onAction };
    const { host, update } = mount(page({ primaryAction, issues: [{ id: "name", message: "The form needs a name.", onSelect }] }));
    flushSync(() => button(host, "Publish").click());
    await frame();
    expect(onAction).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(button(host, "The form needs a name."));
    button(host, "The form needs a name.").click();
    expect(onSelect).toHaveBeenCalledOnce();
    update(page({ primaryAction, issues: [] }));
    button(host, "Publish").click();
    expect(onAction).toHaveBeenCalledOnce();
    update(page({ primaryAction, issues: [{ id: "key", message: "The field needs a key.", onSelect }] }));
    expect(button(host, "The field needs a key.")).toBeUndefined();
  });

  it("runs the primary action once while it is busy", () => {
    const onAction = vi.fn();
    const { host } = mount(page({ primaryAction: { label: "Publish", busyLabel: "Publishing…", busy: true, onAction } }));
    button(host, "Publishing…").click();
    expect(onAction).not.toHaveBeenCalled();
  });

  it("says why the primary action can't run, unless there are issues to show", async () => {
    const onAction = vi.fn();
    const primaryAction = { label: "Publish", busyLabel: "Publishing…", busy: false, disabledReason: "There are no changes to publish.", onAction };
    const { host, update } = mount(page({ primaryAction, issues: [] }));
    button(host, "Publish").click();
    expect(onAction).not.toHaveBeenCalled();
    expect(button(host, "Publish").getAttribute("aria-description")).toBe("There are no changes to publish.");
    update(page({ primaryAction, issues: [{ id: "control", message: "The control is missing.", onSelect() {} }] }));
    flushSync(() => button(host, "Publish").click());
    expect(button(host, "The control is missing.")).toBeTruthy();
  });

  it("lists a warning without stopping the primary action", () => {
    const onAction = vi.fn();
    const warning = { id: "slow", message: "This step has no timeout.", tone: "warning" as const, onSelect() {} };
    const { host, update } = mount(page({ primaryAction: { label: "Publish", busyLabel: "Publishing…", busy: false, onAction }, issues: [warning] }));
    button(host, "Publish").click();
    expect(onAction).toHaveBeenCalledOnce();
    expect(button(host, "1 warning")).toBeTruthy();
    update(page({ issues: [], checking: true }));
    expect(host.querySelector("footer")!.textContent).toBe("Checking…");
  });

  it("keeps an action that can't run focusable, and its options available", () => {
    const onAction = vi.fn(), onUndo = vi.fn();
    const { host } = mount(page({
      history: { canUndo: false, canRedo: true, onUndo, onRedo() {} },
      secondaryAction: { label: "Test run", disabledReason: "Save the form first.", onAction, options: [{ id: "last", label: "Repeat the last run", onSelect() {} }] }
    }));
    button(host, "Undo").click();
    button(host, "Test run").click();
    expect(onUndo).not.toHaveBeenCalled();
    expect(onAction).not.toHaveBeenCalled();
    expect(button(host, "Test run").disabled).toBe(false);
    expect(button(host, "Test run").getAttribute("aria-description")).toBe("Save the form first.");
    expect(button(host, "Test run options").disabled).toBe(false);
  });

  it("mounts a view when it is first opened and keeps its state after that", () => {
    const { host, update } = mount(page({}));
    expect(host.textContent).not.toContain("Source text");
    host.querySelector("input")!.value = "typed";
    update(page({ activeView: "source" }));
    expect(host.textContent).toContain("Source text");
    update(page({}));
    expect(host.querySelector("input")!.value).toBe("typed");
  });

  it("keeps the keyboard in the page when the button that had the focus is gone", () => {
    const { host, update } = mount(page({ save: { state: "failed", message: "The server is not reachable.", onRetry() {} } }));
    button(host, "Try again").focus();
    update(page({ save: { state: "saving" } }));
    expect(host.querySelector("section")!.contains(document.activeElement)).toBe(true);
  });

  it("offers another try when the item could not be loaded", () => {
    const onRetry = vi.fn();
    const { host, update } = mount(page({ views: undefined, error: "The server is not reachable.", onRetry }));
    expect(host.querySelector("[role=alert]")!.textContent).toContain("The form could not be loaded");
    button(host, "Try again").focus();
    button(host, "Try again").click();
    expect(onRetry).toHaveBeenCalledOnce();
    update(page({ loading: true }));
    update(page({}));
    expect(host.querySelector("section")!.contains(document.activeElement)).toBe(true);
  });
});

describe("StudioEditorWorkspace (#6383)", () => {
  function Workspace() {
    const workspace = useRef<StudioEditorWorkspaceHandle>(null);
    return <StudioEditorWorkspace ref={workspace} storageId="test" canvasLabel="Canvas" palette={{ title: "Controls", content: null }} inspector={{ title: "Properties", content: <input aria-label="Label" /> }}>
      <button onClick={() => workspace.current!.revealInspector()}>Field</button>
    </StudioEditorWorkspace>;
  }
  function open(initialWidth: number) {
    let resize!: (width: number) => void;
    vi.stubGlobal("ResizeObserver", class {
      constructor(callback: ResizeObserverCallback) { resize = width => callback([{ contentRect: { width } } as ResizeObserverEntry], this as unknown as ResizeObserver); }
      observe() {}
      disconnect() {}
    });
    const { host } = mount(<Workspace />);
    flushSync(() => resize(initialWidth));
    const press = (name: string) => { button(host, name).focus(); flushSync(() => button(host, name).click()); };
    return { host, press, resize: (width: number) => flushSync(() => resize(width)), workspace: host.querySelector<HTMLElement>(".studio-editor-workspace")! };
  }

  it("opens a panel from the bar and returns the focus to its button", () => {
    const { host, press, workspace } = open(360);
    expect(workspace.dataset.sheet).toBeUndefined();
    press("Controls");
    expect(workspace.dataset.sheet).toBe("palette");
    expect(document.activeElement).toBe(button(host, "Close controls"));
    press("Close controls");
    expect(workspace.dataset.sheet).toBeUndefined();
    expect(document.activeElement).toBe(button(host, "Controls"));
  });

  it("shows the properties of what the user selects, and Escape leads back to it", () => {
    const { host, press, workspace } = open(360);
    press("Field");
    expect(workspace.dataset.sheet).toBe("inspector");
    expect(document.activeElement).toBe(button(host, "Field"));
    host.querySelector("input")!.focus();
    flushSync(() => { host.querySelector("input")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true })); });
    expect(workspace.dataset.sheet).toBeUndefined();
    expect(document.activeElement).toBe(button(host, "Field"));
  });

  it("moves a keyboard user to the first invalid property, and Escape leads back", async () => {
    const workspace = createRef<StudioEditorWorkspaceHandle>();
    const { host } = mount(<StudioEditorWorkspace ref={workspace} storageId="test" canvasLabel="Canvas" palette={{ title: "Controls", content: null }}
      inspector={{ title: "Properties", content: <><button>Back</button><input aria-label="Label" /><input aria-label="Key" aria-invalid="true" /></> }}><button>Field</button></StudioEditorWorkspace>);
    button(host, "Field").focus();
    flushSync(() => workspace.current!.focusInspector());
    await frame();
    const key = host.querySelector<HTMLElement>("[aria-label=Key]")!;
    expect(document.activeElement).toBe(key);
    key.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }));
    expect(document.activeElement).toBe(button(host, "Field"));
  });

  it("keeps the other tabs of the panel, and works without a palette", () => {
    const workspace = (activeTab: string) => <StudioEditorWorkspace storageId="test" canvasLabel="Canvas" inspector={{ title: "Greet", activeTab, onSelectTab() {}, tabs: [
      { id: "inputs", label: "Inputs", content: <input aria-label="Message" /> }, { id: "run", label: "Run", content: <input aria-label="Filter" /> }
    ] }}>Canvas</StudioEditorWorkspace>;
    const { host, update } = mount(workspace("inputs"));
    expect(host.querySelectorAll("aside")).toHaveLength(1);
    expect(host.querySelector("[aria-label=Filter]")).toBeNull();
    host.querySelector<HTMLInputElement>("[aria-label=Message]")!.value = "typed";
    update(workspace("run"));
    expect(host.querySelector("[aria-label=Filter]")).toBeTruthy();
    expect(host.querySelector<HTMLInputElement>("[aria-label=Message]")!.value).toBe("typed");
  });

  it("keeps the panel open in which the user is working when the window becomes narrow", () => {
    const { host, resize, workspace } = open(1200);
    host.querySelector("input")!.focus();
    resize(360);
    expect(workspace.dataset.sheet).toBe("inspector");
  });
});
