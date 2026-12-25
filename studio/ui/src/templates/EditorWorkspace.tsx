import React, { useCallback, useEffect, useImperativeHandle, useLayoutEffect, useRef, useState } from "react";
import { Plus, SlidersHorizontal, X } from "lucide-react";
import { StudioButton } from "../forms/Button";
import { StudioSidePanelActions, StudioSidePanelResizeHandle, useStudioSidePanelLayout, type StudioSidePanel } from "../layout/SidePanelLayout";
import "./EditorWorkspace.css";

export interface StudioEditorPanel {
  title: string;
  content: React.ReactNode;
}

export interface StudioEditorWorkspaceHandle {
  /** For a selection with the pointer. A phone shows the right panel; a wider window leaves a collapsed one alone. */
  revealInspector(): void;
  /** For a selection with the keyboard, or from a list of issues. Opens the right panel and moves the focus to its first field, or to the first invalid one. */
  focusInspector(): void;
}

export interface StudioEditorWorkspaceProps {
  ref?: React.Ref<StudioEditorWorkspaceHandle>;
  /** Lower-case id under which the browser remembers the widths of the panels, such as "task-form". */
  storageId: string;
  /** What the user can add, on the left. */
  palette: StudioEditorPanel;
  /** The properties of what is selected, on the right. */
  inspector: StudioEditorPanel;
  /** Names the area in the middle for assistive technology. */
  canvasLabel: string;
  children: React.ReactNode;
}

/**
 * The canvas of an editor between its two side panels, which the user can resize, collapse and maximize. On a phone the
 * canvas has the full width, and buttons below it open one panel at a time as a sheet.
 */
export function StudioEditorWorkspace({ ref, storageId, palette, inspector, canvasLabel, children }: StudioEditorWorkspaceProps) {
  const layout = useStudioSidePanelLayout({
    paletteWidth: `elsa-studio-${storageId}-palette-width`,
    inspectorWidth: `elsa-studio-${storageId}-inspector-width`,
    paletteCollapsed: `elsa-studio-${storageId}-palette-collapsed`,
    inspectorCollapsed: `elsa-studio-${storageId}-inspector-collapsed`,
    maximized: `elsa-studio-${storageId}-side-panel-maximized`
  });
  const { containerRef, phoneWidth, maximizedSidePanel, setInspectorCollapsed } = layout;
  const [sheet, setSheet] = useState<StudioSidePanel | null>(null);
  const workspace = useRef<HTMLDivElement>(null);
  const setWorkspace = useCallback((element: HTMLDivElement | null) => {
    workspace.current = element;
    containerRef(element);
  }, [containerRef]);
  const opener = useRef<Element | null>(null);
  /** Returns to the control that led to the panel, if it is still there. */
  const focusOpener = () => {
    const target = opener.current;
    if (!(target instanceof HTMLElement) || target === document.body || !target.isConnected) return false;
    target.focus();
    return true;
  };
  const openSheet = (side: StudioSidePanel) => {
    opener.current = document.activeElement;
    setSheet(side);
  };
  useImperativeHandle(ref, () => ({
    revealInspector: () => openSheet("inspector"),
    focusInspector: () => {
      openSheet("inspector");
      setInspectorCollapsed(false);
      // The new selection is on screen in the next frame.
      requestAnimationFrame(() => {
        const content = workspace.current?.querySelector('[data-studio-side-panel="inspector"] > .studio-editor-panel-content');
        const target = ["[aria-invalid='true']", ":is(input, select, textarea, [contenteditable='true'])", "button"].map(selector => content?.querySelector<HTMLElement>(`${selector}:not(:disabled)`)).find(Boolean);
        target?.focus();
      });
    }
  }), [setInspectorCollapsed]);

  // A window that becomes narrow keeps the panel open in which the user is working.
  useLayoutEffect(() => {
    const focused = document.activeElement?.closest<HTMLElement>("[data-studio-side-panel]");
    if (phoneWidth && focused && workspace.current?.contains(focused)) setSheet(focused.dataset.studioSidePanel as StudioSidePanel);
  }, [phoneWidth]);
  // An open sheet replaces the buttons below the canvas, and a closed one takes its own controls away.
  const shown = useRef(sheet);
  useEffect(() => {
    const closed = shown.current;
    shown.current = sheet;
    const root = workspace.current;
    if (!phoneWidth || !root || closed === sheet) return;
    const bar = root.querySelector<HTMLElement>(".studio-editor-panel-bar")!;
    if (sheet) {
      if (bar.contains(document.activeElement)) root.querySelector<HTMLElement>(`[data-studio-side-panel="${sheet}"] > header button`)?.focus();
      return;
    }
    const focused = document.activeElement;
    if (focused !== document.body && !focused?.closest("[data-studio-side-panel]")) return;
    if (!focusOpener()) bar.querySelector<HTMLElement>(`[data-side="${closed}"]`)?.focus();
  }, [phoneWidth, sheet]);

  const panel = (side: StudioSidePanel, { title, content }: StudioEditorPanel) => <aside aria-label={title} data-studio-side-panel={side}
    onKeyDown={event => {
      if (maximizedSidePanel && !phoneWidth || !isUnusedEscape(event)) return;
      event.preventDefault();
      if (phoneWidth) setSheet(null);
      else if (side === "inspector") focusOpener();
    }}>
    <header>
      <h3>{title}</h3>
      {phoneWidth ? <StudioButton variant="ghost" size="sm" aria-label={`Close ${title.toLowerCase()}`} onClick={() => setSheet(null)}><X size={16} aria-hidden="true" /></StudioButton>
        : <StudioSidePanelActions side={side} panelLabel={title.toLowerCase()} collapsed={side === "palette" ? layout.paletteCollapsed : layout.inspectorCollapsed} maximized={maximizedSidePanel === side}
          onToggleCollapsed={() => layout.toggleSidePanelCollapsed(side)} onToggleMaximized={() => layout.toggleSidePanelMaximized(side)} />}
    </header>
    <div className="studio-editor-panel-content">{content}</div>
  </aside>;
  const resizeHandle = (side: StudioSidePanel) => <StudioSidePanelResizeHandle side={side} panelLabel={(side === "palette" ? palette : inspector).title.toLowerCase()}
    visible={(side === "palette" ? layout.paletteExpanded : layout.inspectorExpanded) && !maximizedSidePanel}
    value={side === "palette" ? layout.paletteWidth : layout.inspectorWidth} min={side === "palette" ? layout.paletteMinimumWidth : layout.inspectorMinimumWidth} max={side === "palette" ? 460 : 560}
    onPointerDown={event => layout.startSidePanelResize(side, event)} onKeyDown={event => layout.handleSidePanelResizeKeyDown(side, event)} />;
  const state = phoneWidth ? { "data-phone": true, "data-sheet": sheet ?? undefined } : {
    "data-palette": layout.paletteCollapsed ? "collapsed" : "open", "data-inspector": layout.inspectorCollapsed ? "collapsed" : "open",
    "data-maximized": maximizedSidePanel ?? undefined
  };

  return <div ref={setWorkspace} className="studio-editor-workspace" {...state}
    style={{ "--palette-width": `${layout.paletteWidth}px`, "--inspector-width": `${layout.inspectorWidth}px` } as React.CSSProperties}>
    {panel("palette", palette)}
    {phoneWidth ? null : resizeHandle("palette")}
    <section aria-label={canvasLabel}>{children}</section>
    {phoneWidth ? <div className="studio-editor-panel-bar">
      <StudioButton variant="ghost" data-side="palette" onClick={() => openSheet("palette")}><Plus size={16} aria-hidden="true" />{palette.title}</StudioButton>
      <StudioButton variant="ghost" data-side="inspector" onClick={() => openSheet("inspector")}><SlidersHorizontal size={16} aria-hidden="true" />{inspector.title}</StudioButton>
    </div> : resizeHandle("inspector")}
    {panel("inspector", inspector)}
  </div>;
}

/** An open menu, dialog or completion list uses Escape itself, also when it is rendered outside the panel. */
function isUnusedEscape(event: React.KeyboardEvent<HTMLElement>) {
  if (event.key !== "Escape" || event.defaultPrevented) return false;
  const target = event.target as Element;
  return event.currentTarget.contains(target) && !target.closest("[role='dialog'], [role='menu'], [role='listbox']");
}
