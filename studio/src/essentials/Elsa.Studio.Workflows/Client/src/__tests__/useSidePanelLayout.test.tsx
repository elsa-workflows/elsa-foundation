import React from "react";
import { createRoot, type Root } from "react-dom/client";
import { flushSync } from "react-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  workflowInspectorCollapsedStorageKey,
  workflowInspectorWidthStorageKey,
  workflowPaletteCollapsedStorageKey,
  workflowPaletteWidthStorageKey,
  workflowSidePanelMaximizedStorageKey
} from "../workflow-editor/constants";
import { resolveAdaptiveSidePanelLayout, useSidePanelLayout } from "../workflow-editor/useSidePanelLayout";

type Layout = ReturnType<typeof useSidePanelLayout>;

let container: HTMLDivElement;
let root: Root;
let resize: ((width: number) => void) | undefined;
let layout: Layout;

beforeEach(() => {
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
  resize = undefined;
  vi.stubGlobal("ResizeObserver", class {
    constructor(callback: ResizeObserverCallback) {
      resize = width => callback([{ contentRect: { width } } as ResizeObserverEntry], this as unknown as ResizeObserver);
    }
    observe() {}
    disconnect() {}
  });
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
  window.localStorage.clear();
  vi.unstubAllGlobals();
});

describe("adaptive workflow side-panel layout", () => {
  it("constrains saved maximum widths at 1280px and restores them at 1440px without rewriting preferences", async () => {
    window.localStorage.setItem(workflowPaletteWidthStorageKey, "460");
    window.localStorage.setItem(workflowInspectorWidthStorageKey, "560");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));

    flushSync(() => resize?.(1280));
    await vi.waitFor(() => expect(layout.editorBodyStyle["--wf-inspector-width"]).toBe("498px"));
    expect(layout.editorBodyStyle["--wf-palette-width"]).toBe("402px");
    expect(layout.paletteWidth + layout.inspectorWidth + 20 + 360).toBeLessThanOrEqual(1280);
    expect(window.localStorage.getItem(workflowPaletteWidthStorageKey)).toBe("460");
    expect(window.localStorage.getItem(workflowInspectorWidthStorageKey)).toBe("560");

    flushSync(() => resize?.(1440));
    await vi.waitFor(() => expect(layout.editorBodyStyle["--wf-inspector-width"]).toBe("560px"));
    expect(layout.editorBodyStyle["--wf-palette-width"]).toBe("460px");
    expect(layout.paletteWidth + layout.inspectorWidth + 20 + 360).toBeLessThanOrEqual(1440);
    expect(window.localStorage.getItem(workflowPaletteWidthStorageKey)).toBe("460");
    expect(window.localStorage.getItem(workflowInspectorWidthStorageKey)).toBe("560");

    flushSync(() => resize?.(1280));
    await vi.waitFor(() => expect(layout.editorBodyStyle["--wf-inspector-width"]).toBe("498px"));
    expect(window.localStorage.getItem(workflowPaletteWidthStorageKey)).toBe("460");
    expect(window.localStorage.getItem(workflowInspectorWidthStorageKey)).toBe("560");

    flushSync(() => layout.handleSidePanelResizeKeyDown("inspector", {
      key: "ArrowLeft",
      preventDefault: vi.fn()
    } as unknown as React.KeyboardEvent<HTMLDivElement>));
    expect(layout.editorBodyStyle["--wf-inspector-width"]).toBe("514px");
    expect(layout.editorBodyStyle["--wf-palette-width"]).toBe("386px");
    expect(window.localStorage.getItem(workflowInspectorWidthStorageKey)).toBe("514");

    flushSync(() => resize?.(1440));
    await vi.waitFor(() => expect(layout.editorBodyStyle["--wf-inspector-width"]).toBe("514px"));
    expect(layout.editorBodyStyle["--wf-palette-width"]).toBe("460px");
    expect(window.localStorage.getItem(workflowPaletteWidthStorageKey)).toBe("460");
  });

  it("does not reserve palette width or a palette resize handle when the palette is absent", async () => {
    window.localStorage.setItem(workflowPaletteWidthStorageKey, "460");
    window.localStorage.setItem(workflowInspectorWidthStorageKey, "560");
    renderLayout(false);
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));

    flushSync(() => resize?.(1204));
    await vi.waitFor(() => expect(layout.editorBodyStyle["--wf-inspector-width"]).toBe("560px"));
    expect(layout.paletteWidth).toBe(0);
    expect(layout.paletteMinimumWidth).toBe(0);
    expect(layout.inspectorWidth).toBe(560);
    expect(layout.inspectorMinimumWidth).toBe(260);
    expect(layout.paletteWidth + layout.inspectorWidth + 10 + 360).toBeLessThanOrEqual(1204);
  });

  it("starts a 700px tablet on the canvas and sheets an opened inspector without rewriting saved preferences", async () => {
    window.localStorage.setItem(workflowPaletteWidthStorageKey, "460");
    window.localStorage.setItem(workflowInspectorWidthStorageKey, "560");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));

    flushSync(() => resize?.(700));
    await vi.waitFor(() => expect(container.firstElementChild?.className).toContain("palette-collapsed"));
    expect(classes()).toEqual(expect.arrayContaining(["phone-layout", "palette-collapsed", "inspector-collapsed"]));
    expect(layout.paletteWidth).toBe(42);
    expect(layout.inspectorWidth).toBe(42);

    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(container.firstElementChild?.className).toContain("inspector-collapsed");
    expect(container.firstElementChild?.className).not.toContain("palette-collapsed");
    expect(layout.paletteWidth).toBe(378);
    expect(layout.inspectorWidth).toBe(42);

    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.inspectorSheet).toBe(true);
    expect(classes()).toEqual(expect.arrayContaining(["phone-layout", "inspector-sheet"]));
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("false");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");

    flushSync(() => layout.showCanvas());
    expect(layout.inspectorSheet).toBe(false);
    expect(classes()).toContain("inspector-collapsed");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
    expect(window.localStorage.getItem(workflowPaletteWidthStorageKey)).toBe("460");
    expect(window.localStorage.getItem(workflowInspectorWidthStorageKey)).toBe("560");
  });

  it("keeps a constrained panel steady on pointer down and starts the first drag from its rendered width", async () => {
    window.localStorage.setItem(workflowPaletteWidthStorageKey, "460");
    window.localStorage.setItem(workflowInspectorWidthStorageKey, "560");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));

    flushSync(() => resize?.(1280));
    await vi.waitFor(() => expect(layout.editorBodyStyle["--wf-inspector-width"]).toBe("498px"));

    flushSync(() => layout.startSidePanelResize("inspector", {
      clientX: 500,
      preventDefault: vi.fn()
    } as unknown as React.PointerEvent<HTMLDivElement>));
    expect(layout.editorBodyStyle["--wf-inspector-width"]).toBe("498px");
    expect(layout.editorBodyStyle["--wf-palette-width"]).toBe("402px");

    flushSync(() => window.dispatchEvent(new MouseEvent("pointermove", { clientX: 484 })));
    expect(layout.editorBodyStyle["--wf-inspector-width"]).toBe("514px");
    expect(layout.editorBodyStyle["--wf-palette-width"]).toBe("386px");
    expect(window.localStorage.getItem(workflowInspectorWidthStorageKey)).toBe("514");
    window.dispatchEvent(new Event("pointerup"));
  });

  it("keeps a temporarily expanded compact palette open during keyboard and pointer resize", async () => {
    window.localStorage.setItem(workflowPaletteWidthStorageKey, "460");
    window.localStorage.setItem(workflowInspectorWidthStorageKey, "560");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));

    flushSync(() => resize?.(700));
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.editorBodyClassName).not.toContain("palette-collapsed");
    expect(layout.inspectorCollapsed).toBe(true);
    expect(layout.paletteWidth).toBe(378);

    flushSync(() => layout.handleSidePanelResizeKeyDown("palette", {
      key: "ArrowLeft",
      preventDefault: vi.fn()
    } as unknown as React.KeyboardEvent<HTMLDivElement>));
    expect(layout.editorBodyClassName).not.toContain("palette-collapsed");
    expect(layout.paletteWidth).toBe(362);

    flushSync(() => layout.startSidePanelResize("palette", {
      clientX: 500,
      preventDefault: vi.fn()
    } as unknown as React.PointerEvent<HTMLDivElement>));
    expect(layout.editorBodyClassName).not.toContain("palette-collapsed");
    flushSync(() => window.dispatchEvent(new MouseEvent("pointermove", { clientX: 508 })));
    expect(layout.editorBodyClassName).not.toContain("palette-collapsed");
    expect(layout.paletteWidth).toBe(370);
    expect(layout.inspectorCollapsed).toBe(true);
    window.dispatchEvent(new Event("pointerup"));
  });

  it("opens the inspector for programmatic actions while the compact palette is selected", async () => {
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(700));
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.inspectorExpanded).toBe(false);

    flushSync(() => layout.setInspectorCollapsed(false));
    expect(layout.inspectorExpanded).toBe(true);
    expect(layout.paletteCollapsed).toBe(true);
  });

  it.each(["palette", "inspector"] as const)("retains the chosen phone %s when its workspace is temporarily hidden", async side => {
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(364));
    flushSync(() => layout.toggleSidePanelCollapsed(side));
    expect(side === "palette" ? layout.paletteExpanded : layout.inspectorExpanded).toBe(true);

    flushSync(() => resize?.(0));
    flushSync(() => resize?.(364));

    await vi.waitFor(() => expect(side === "palette" ? layout.paletteExpanded : layout.inspectorExpanded).toBe(true));
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("false");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
  });

  it("leaves enough room for both preferred panels at a standard desktop width", () => {
    const resolved = resolveAdaptiveSidePanelLayout({
      containerWidth: 1440,
      preferredPaletteWidth: 460,
      preferredInspectorWidth: 560,
      paletteCollapsed: false,
      inspectorCollapsed: false,
      maximizedSidePanel: null,
      responsiveExpandedSide: null
    });

    expect(resolved).toMatchObject({
      paletteWidth: 460,
      inspectorWidth: 560,
      paletteCollapsed: false,
      inspectorCollapsed: false,
      autoCollapsePalette: false
    });
  });

  it("starts phones on the canvas and switches tools without changing saved panel preferences", async () => {
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(364));
    expect(layout.paletteCollapsed).toBe(true);
    expect(layout.inspectorCollapsed).toBe(true);
    expect(364 - layout.paletteWidth - layout.inspectorWidth - 20).toBe(260);
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("false");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
    for (const side of ["palette", "inspector"] as const) {
      flushSync(() => layout.toggleSidePanelCollapsed(side));
      expect(side === "palette" ? layout.paletteExpanded : layout.inspectorExpanded).toBe(true);
      flushSync(() => layout.toggleSidePanelCollapsed(side));
      expect(layout.paletteCollapsed).toBe(true);
      expect(layout.inspectorCollapsed).toBe(true);
    }
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    flushSync(() => layout.toggleSidePanelMaximized("inspector"));
    expect(layout.maximizedSidePanel).toBe("inspector");
    flushSync(() => window.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape" })));
    expect(layout.maximizedSidePanel).toBeNull();
    expect(layout.inspectorExpanded).toBe(true);
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
    flushSync(() => resize?.(1280));
    expect(layout.paletteExpanded).toBe(true);
    expect(layout.inspectorExpanded).toBe(true);
  });

  it.each([true, false])("gives a phone inspector the whole workbench as a sheet and returns to the canvas (palette present: %s)", async palettePresent => {
    renderLayout(palettePresent);
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(360));
    expect(classes()).toContain("phone-layout");
    expect(classes()).not.toContain("inspector-sheet");

    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.inspectorSheet).toBe(true);
    expect(classes()).toEqual(expect.arrayContaining(["phone-layout", "inspector-sheet"]));

    flushSync(() => layout.toggleSidePanelMaximized("inspector"));
    expect(classes()).toContain("inspector-maximized");
    expect(classes()).not.toContain("inspector-sheet");
    flushSync(() => layout.toggleSidePanelMaximized("inspector"));
    expect(classes()).toContain("inspector-sheet");

    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.inspectorSheet).toBe(false);
    expect(classes()).not.toContain("inspector-sheet");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");

    flushSync(() => resize?.(1280));
    expect(classes()).not.toContain("phone-layout");
    expect(classes()).not.toContain("inspector-sheet");
  });

  it("gives a 768px tablet inspector the whole workbench as a sheet so the canvas is not a 260px sliver", async () => {
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(768));
    expect(classes()).toContain("phone-layout");
    expect(classes()).not.toContain("inspector-sheet");
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.inspectorSheet).toBe(true);
    expect(classes()).toEqual(expect.arrayContaining(["phone-layout", "inspector-sheet"]));
    flushSync(() => layout.showCanvas());
    expect(layout.inspectorSheet).toBe(false);
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");

    flushSync(() => resize?.(769));
    expect(classes()).not.toContain("phone-layout");
    expect(layout.phoneWidth).toBe(false);
    expect(layout.inspectorExpanded).toBe(true);
    expect(layout.inspectorSheet).toBe(false);
  });

  it("collapses a maximized phone inspector to the canvas without saving it as collapsed", async () => {
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(360));
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    flushSync(() => layout.toggleSidePanelMaximized("inspector"));
    expect(layout.maximizedSidePanel).toBe("inspector");

    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.maximizedSidePanel).toBeNull();
    expect(layout.inspectorExpanded).toBe(false);
    expect(layout.inspectorSheet).toBe(false);
    expect(classes()).toContain("inspector-collapsed");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
  });

  it("makes the palette a rail beside a phone-opened inspector saved as collapsed, without rewriting either preference", async () => {
    window.localStorage.setItem(workflowInspectorCollapsedStorageKey, "true");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(700));
    expect(layout.paletteExpanded).toBe(true);
    expect(layout.inspectorExpanded).toBe(false);

    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.inspectorExpanded).toBe(true);
    expect(layout.paletteCollapsed).toBe(true);
    expect([layout.paletteWidth, layout.inspectorWidth]).toEqual([42, 320]);

    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteExpanded).toBe(true);
    expect(layout.inspectorExpanded).toBe(false);

    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteCollapsed).toBe(true);
    expect(layout.inspectorExpanded).toBe(true);
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("false");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("true");
  });

  it("keeps the side panel the user opened while a compact workbench is resized, and both panels above 900px", async () => {
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(700));
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect([layout.paletteExpanded, layout.inspectorExpanded]).toEqual([true, false]);

    flushSync(() => resize?.(768));
    expect([layout.paletteExpanded, layout.inspectorExpanded]).toEqual([true, false]);
    flushSync(() => resize?.(700));
    expect([layout.paletteExpanded, layout.inspectorExpanded]).toEqual([true, false]);
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect([layout.paletteCollapsed, layout.inspectorExpanded]).toEqual([true, true]);
    expect([layout.paletteWidth, layout.inspectorWidth]).toEqual([42, 320]);

    flushSync(() => resize?.(901));
    expect([layout.paletteExpanded, layout.inspectorExpanded]).toEqual([true, true]);
  });

  it.each([820, 900])("shows one side panel at a time on a compact %spx workbench without rewriting saved preferences", async width => {
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(width));
    expect(layout.phoneWidth).toBe(false);
    expect([layout.paletteCollapsed, layout.inspectorExpanded, layout.inspectorSheet]).toEqual([true, true, false]);
    expect([layout.paletteWidth, layout.inspectorWidth]).toEqual([42, 320]);

    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect([layout.paletteExpanded, layout.inspectorCollapsed]).toEqual([true, true]);
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect([layout.paletteCollapsed, layout.inspectorExpanded]).toEqual([true, true]);
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect([layout.paletteCollapsed, layout.inspectorExpanded]).toEqual([true, true]);
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("false");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
  });

  it.each([820, 768, 400])("opens a palette saved as collapsed for the session beside the %spx inspector, without rewriting it", async width => {
    window.localStorage.setItem(workflowPaletteCollapsedStorageKey, "true");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(width));
    if (layout.phoneWidth) flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect([layout.paletteCollapsed, layout.inspectorExpanded]).toEqual([true, true]);

    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect([layout.paletteExpanded, layout.inspectorExpanded]).toEqual([true, false]);
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect([layout.paletteCollapsed, layout.inspectorExpanded]).toEqual([true, true]);
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("true");

    // Opened again for the session, it stays open on a wide workbench while the saved preference keeps it collapsed.
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    flushSync(() => resize?.(1280));
    expect(layout.paletteExpanded).toBe(true);
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("true");
  });

  it("saves palette toggles as on main where the palette has the compact workbench to itself", async () => {
    window.localStorage.setItem(workflowPaletteCollapsedStorageKey, "true");
    window.localStorage.setItem(workflowInspectorCollapsedStorageKey, "true");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(820));
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteExpanded).toBe(true);
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("false");
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteCollapsed).toBe(true);
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("true");
  });

  it.each([360, 501])("keeps a saved maximized palette maximized and open at %spx", async width => {
    window.localStorage.setItem(workflowSidePanelMaximizedStorageKey, "palette");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(width));
    expect(layout.maximizedSidePanel).toBe("palette");
    expect(layout.paletteExpanded).toBe(true);
    expect(classes()).not.toContain("palette-collapsed");
  });

  it.each([
    ["palette", 820, [true, false]],
    ["inspector", 700, [false, true]]
  ] as const)("keeps the %s the user is working in open when a wide workbench narrows to %spx", async (side, width, expected) => {
    flushSync(() => root.render(<PanelsHarness />));
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(1280));
    expect([layout.paletteExpanded, layout.inspectorExpanded]).toEqual([true, true]);
    container.querySelector<HTMLButtonElement>(`.wf-${side} button`)!.focus();
    flushSync(() => resize?.(width));
    expect([layout.paletteExpanded, layout.inspectorExpanded]).toEqual(expected);
  });

  it("does not open a palette rail that holds focus when the layout classes sit on an inner element", async () => {
    flushSync(() => root.render(<PanelsHarness classesOnInnerElement />));
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(820));
    expect([layout.paletteCollapsed, layout.inspectorExpanded]).toEqual([true, true]);
    container.querySelector<HTMLButtonElement>(".wf-palette button")!.focus();
    flushSync(() => resize?.(810));
    expect([layout.paletteCollapsed, layout.inspectorExpanded]).toEqual([true, true]);
  });

  it.each([
    ["a Maximize", () => layout.toggleSidePanelMaximized("palette")],
    ["a keyboard resize", () => layout.handleSidePanelResizeKeyDown("palette", { key: "ArrowRight", preventDefault() {} } as unknown as React.KeyboardEvent<HTMLDivElement>)],
    ["a pointer resize", () => {
      layout.startSidePanelResize("palette", { clientX: 100, preventDefault() {} } as unknown as React.PointerEvent<HTMLDivElement>);
      window.dispatchEvent(new Event("pointerup"));
    }]
  ] as const)("collapses a session-opened palette in one click after %s saved it as open", async (_, step) => {
    window.localStorage.setItem(workflowPaletteCollapsedStorageKey, "true");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(820));
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteExpanded).toBe(true);
    flushSync(() => step());
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("false");
    flushSync(() => resize?.(1280));

    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteCollapsed).toBe(true);
    expect(layout.maximizedSidePanel).toBeNull();
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("true");
  });

  it.each([
    ["the palette alone at 360px", 360, true, [502, 700, 820, 1280]],
    ["the palette beside a requested 700px inspector", 700, false, [769, 820, 900, 1280]]
  ] as const)("keeps %s opened for the session while the workbench widens, until the user closes it", async (_, width, inspectorSavedCollapsed, wider) => {
    window.localStorage.setItem(workflowPaletteCollapsedStorageKey, "true");
    window.localStorage.setItem(workflowInspectorCollapsedStorageKey, String(inspectorSavedCollapsed));
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(width));
    if (!inspectorSavedCollapsed) flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteExpanded).toBe(true);
    for (const next of wider) {
      flushSync(() => resize?.(next));
      expect(layout.paletteExpanded).toBe(true);
    }
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteCollapsed).toBe(true);
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("true");
  });

  it.each([
    [360, true, [42, 42]],
    [500, true, [42, 42]],
    [502, false, [180, 42]],
    [768, false, [260, 42]]
  ] as const)("makes a saved open palette a rail beside a saved collapsed inspector only where it would squeeze the %spx canvas", async (width, rail, widths) => {
    window.localStorage.setItem(workflowInspectorCollapsedStorageKey, "true");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(width));
    expect(layout.paletteCollapsed).toBe(rail);
    expect([layout.paletteWidth, layout.inspectorWidth]).toEqual(widths);
    if (!rail) return;

    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteExpanded).toBe(true);
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect(layout.paletteCollapsed).toBe(true);
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("false");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("true");
  });

  it.each([
    ["an opened Test Run panel", (current: Layout) => current.setInspectorCollapsed(false)],
    ["a maximized and restored inspector", (current: Layout) => current.toggleSidePanelMaximized("inspector")]
  ] as const)("starts a phone on the canvas after %s on a wider workbench", async (_, step) => {
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(1280));
    flushSync(() => step(layout));
    if (layout.maximizedSidePanel) flushSync(() => layout.toggleSidePanelMaximized("inspector"));
    expect(layout.maximizedSidePanel).toBeNull();
    expect(layout.inspectorExpanded).toBe(true);

    flushSync(() => resize?.(360));
    expect(layout.inspectorExpanded).toBe(false);
    expect(layout.inspectorSheet).toBe(false);
  });

  it.each([false, true])("switches a phone-opened 768px inspector and the palette, and returns to the inspector (palette saved collapsed: %s)", async paletteSavedCollapsed => {
    window.localStorage.setItem(workflowPaletteCollapsedStorageKey, String(paletteSavedCollapsed));
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(768));
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect([layout.paletteCollapsed, layout.inspectorExpanded]).toEqual([true, true]);

    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect([layout.paletteExpanded, layout.inspectorExpanded]).toEqual([true, false]);
    flushSync(() => layout.toggleSidePanelCollapsed("palette"));
    expect([layout.paletteCollapsed, layout.inspectorExpanded]).toEqual([true, true]);
    expect([layout.paletteWidth, layout.inspectorWidth]).toEqual([42, 320]);
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
  });

  it("keeps canvas priority without a palette and restores an explicitly opened inspector", async () => {
    renderLayout(false);
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(364));
    expect(layout.paletteWidth).toBe(0);
    expect(layout.inspectorCollapsed).toBe(true);
    expect(364 - layout.inspectorWidth - 10).toBeGreaterThanOrEqual(260);
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.inspectorExpanded).toBe(true);
    flushSync(() => layout.toggleSidePanelMaximized("inspector"));
    flushSync(() => window.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape" })));
    expect(layout.inspectorExpanded).toBe(true);
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.inspectorCollapsed).toBe(true);
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
  });

  it("starts phones on the canvas even with a saved single inspector, and keeps that preference", async () => {
    window.localStorage.setItem(workflowPaletteCollapsedStorageKey, "true");
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(364));
    expect(layout.paletteCollapsed).toBe(true);
    expect(layout.inspectorExpanded).toBe(false);
    expect(classes()).not.toContain("inspector-sheet");
    expect(window.localStorage.getItem(workflowPaletteCollapsedStorageKey)).toBe("true");
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
    flushSync(() => resize?.(1280));
    expect(layout.inspectorExpanded).toBe(true);
  });

  it.each([
    ["a saved collapsed palette", true, { [workflowPaletteCollapsedStorageKey]: "true" }],
    ["no palette and a saved collapsed palette", false, { [workflowPaletteCollapsedStorageKey]: "true" }],
    ["a saved collapsed inspector", true, { [workflowInspectorCollapsedStorageKey]: "true" }]
  ] as const)("opens and leaves the phone inspector sheet with %s without rewriting saved preferences", async (_, palettePresent, saved) => {
    for (const [key, value] of Object.entries(saved)) window.localStorage.setItem(key, value);
    const before = { ...window.localStorage };
    renderLayout(palettePresent);
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(360));
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.inspectorSheet).toBe(true);
    flushSync(() => layout.showCanvas());
    expect(layout.inspectorExpanded).toBe(false);
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    expect(layout.inspectorExpanded).toBe(false);
    for (const key of [workflowPaletteCollapsedStorageKey, workflowInspectorCollapsedStorageKey]) {
      expect(window.localStorage.getItem(key) ?? "false").toBe(before[key] ?? "false");
    }
  });

  it("leaves a maximized phone inspector for the canvas and restores the desktop panels", async () => {
    renderLayout();
    await vi.waitFor(() => expect(resize).toBeTypeOf("function"));
    flushSync(() => resize?.(360));
    flushSync(() => layout.toggleSidePanelCollapsed("inspector"));
    flushSync(() => layout.toggleSidePanelMaximized("inspector"));
    expect(layout.maximizedSidePanel).toBe("inspector");
    flushSync(() => layout.showCanvas());
    expect(layout.maximizedSidePanel).toBeNull();
    expect(layout.inspectorExpanded).toBe(false);
    expect(window.localStorage.getItem(workflowInspectorCollapsedStorageKey)).toBe("false");
    flushSync(() => resize?.(1280));
    expect(classes()).not.toContain("inspector-collapsed");
    expect(layout.inspectorExpanded).toBe(true);
  });

  it("preserves the compact inspector minimum by reducing canvas reserve only when needed", () => {
    const resolve = (containerWidth: number) => resolveAdaptiveSidePanelLayout({
      containerWidth,
      preferredPaletteWidth: 460,
      preferredInspectorWidth: 560,
      paletteCollapsed: false,
      inspectorCollapsed: false,
      maximizedSidePanel: null,
      responsiveExpandedSide: "inspector",
      inspectorRequested: true
    });

    const compact = resolve(500);
    expect(compact).toMatchObject({
      paletteWidth: 42,
      inspectorWidth: 260,
      paletteCollapsed: true,
      inspectorCollapsed: false,
      paletteMinimumWidth: 42,
      inspectorMinimumWidth: 260
    });
    expect(500 - compact.paletteWidth - compact.inspectorWidth - 20).toBe(178);

    const tooNarrow = resolve(320);
    expect(tooNarrow.paletteWidth).toBe(42);
    expect(tooNarrow.inspectorWidth).toBe(258);
    expect(tooNarrow.inspectorMinimumWidth).toBe(tooNarrow.inspectorWidth);
    expect(tooNarrow.inspectorMinimumWidth).toBeLessThanOrEqual(tooNarrow.inspectorWidth);
  });
});

function classes() {
  return layout.editorBodyClassName.split(" ");
}

/** Renders focusable panels; the form designer puts the layout classes on an element inside the measured one. */
function PanelsHarness({ classesOnInnerElement = false }: { classesOnInnerElement?: boolean }) {
  layout = useSidePanelLayout(undefined, { palettePresent: true });
  const panels = (
    <>
      <aside className="wf-palette"><button type="button">Search activities</button></aside>
      <aside className="wf-inspector"><button type="button">Text</button></aside>
    </>
  );
  return classesOnInnerElement
    ? <div ref={layout.containerRef}><div className={layout.editorBodyClassName}>{panels}</div></div>
    : <div ref={layout.containerRef} className={layout.editorBodyClassName}>{panels}</div>;
}

function renderLayout(palettePresent = true) {
  flushSync(() => root.render(<LayoutHarness palettePresent={palettePresent} />));
}

function LayoutHarness({ palettePresent }: { palettePresent: boolean }) {
  layout = useSidePanelLayout(undefined, { palettePresent });
  return <div ref={layout.containerRef} className={layout.editorBodyClassName} style={layout.editorBodyStyle} />;
}
