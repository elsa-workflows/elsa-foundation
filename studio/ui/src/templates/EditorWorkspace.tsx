import React, { useCallback, useEffect, useId, useImperativeHandle, useLayoutEffect, useRef, useState } from "react";
import { Plus, SlidersHorizontal, X } from "lucide-react";
import { OverflowMenu } from "../disclosure/OverflowMenu";
import type { OverflowMenuItem } from "../disclosure/types";
import { StudioButton } from "../forms/Button";
import { StudioSidePanelActions, StudioSidePanelResizeHandle, useStudioSidePanelLayout, type StudioSidePanel } from "../layout/SidePanelLayout";
import { StudioTabPanel, StudioTabs } from "../layout/Tabs";
import { useVisited } from "./useVisited";
import "./EditorWorkspace.css";

export interface StudioEditorPanel {
  title: string;
  content: React.ReactNode;
}

/** A panel with several views of the same subject. A view is mounted when the user first opens it, and kept after that. */
export interface StudioEditorTabbedPanel {
  title: string;
  /** The name of what is selected. It is shown in place of the title, which keeps naming the panel itself. */
  subject?: string;
  /** The less used actions on what is selected. */
  menu?: OverflowMenuItem[];
  /** What the user must know about the selection on every tab, above the tabs. */
  notice?: React.ReactNode;
  /** `count` is the number of items on the tab, so that the user need not open it to see that there are none. */
  tabs: readonly { id: string; label: string; count?: number; content: React.ReactNode }[];
  activeTab: string;
  onSelectTab(id: string): void;
}

export interface StudioEditorWorkspaceHandle {
  /** For a selection with the pointer. A phone shows the right panel; a wider window leaves a collapsed one alone. */
  revealInspector(): void;
  /** For news in the right panel, such as a test run that started. Opens the panel, also a collapsed one, and leaves the focus where it is. */
  openInspector(): void;
  /** For a selection with the keyboard, or from a list of issues. Opens the right panel and moves the focus to its first field, or to the first invalid one. */
  focusInspector(): void;
  /** Closes the sheet on a phone and restores a maximized panel, such as after the user chose what to add. */
  showCanvas(): void;
}

export interface StudioEditorWorkspaceProps {
  ref?: React.Ref<StudioEditorWorkspaceHandle>;
  /** Lower-case id under which the browser remembers the widths of the panels, such as "task-form". */
  storageId: string;
  /** What the user can add, on the left. Leave it out for an item that can't be changed. */
  palette?: StudioEditorPanel;
  /** The properties of what is selected, on the right. */
  inspector: StudioEditorPanel | StudioEditorTabbedPanel;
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
  }, { palettePresent: Boolean(palette) });
  const { containerRef, phoneWidth, maximizedSidePanel, setInspectorCollapsed, restoreSidePanel } = layout;
  const [sheet, setSheet] = useState<StudioSidePanel | null>(null);
  // The item can become read-only while the user adds to it.
  if (sheet === "palette" && !palette) setSheet(null);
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
    openInspector: () => {
      openSheet("inspector");
      setInspectorCollapsed(false);
    },
    focusInspector: () => {
      openSheet("inspector");
      setInspectorCollapsed(false);
      // The new selection is on screen in the next frame.
      requestAnimationFrame(() => {
        const content = workspace.current?.querySelector('[data-studio-side-panel="inspector"] > .studio-editor-panel-content:not([hidden])');
        const target = ["[aria-invalid='true']", ":is(input, select, textarea, [contenteditable='true'])", "button"].map(selector => content?.querySelector<HTMLElement>(`${selector}:not(:disabled)`)).find(Boolean);
        target?.focus();
      });
    },
    showCanvas: () => {
      setSheet(null);
      restoreSidePanel();
    }
  }), [restoreSidePanel, setInspectorCollapsed]);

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
    if (!focusOpener()) (bar.querySelector<HTMLElement>(`[data-side="${closed}"]`) ?? bar.querySelector("button"))?.focus();
  }, [phoneWidth, sheet]);

  const panel = (side: StudioSidePanel, title: string, content: React.ReactNode, { subject = title, menu = [] }: Pick<StudioEditorTabbedPanel, "subject" | "menu"> = {}) => <aside aria-label={title} data-studio-side-panel={side}
    onKeyDown={event => {
      if (maximizedSidePanel && !phoneWidth || !isUnusedEscape(event)) return;
      event.preventDefault();
      if (phoneWidth) setSheet(null);
      else if (side === "inspector") focusOpener();
    }}>
    <header>
      <h3 title={subject}>{subject}</h3>
      {menu.length ? <OverflowMenu items={menu} ariaLabel={`More actions for ${subject}`} /> : null}
      {phoneWidth ? <StudioButton variant="ghost" size="sm" aria-label={`Close ${title.toLowerCase()}`} onClick={() => setSheet(null)}><X size={16} aria-hidden="true" /></StudioButton>
        : <StudioSidePanelActions side={side} panelLabel={title.toLowerCase()} collapsed={side === "palette" ? layout.paletteCollapsed : layout.inspectorCollapsed} maximized={maximizedSidePanel === side}
          onToggleCollapsed={() => layout.toggleSidePanelCollapsed(side)} onToggleMaximized={() => layout.toggleSidePanelMaximized(side)} />}
    </header>
    {content}
  </aside>;
  const resizeHandle = (side: StudioSidePanel, title: string) => <StudioSidePanelResizeHandle side={side} panelLabel={title.toLowerCase()}
    visible={(side === "palette" ? layout.paletteExpanded : layout.inspectorExpanded) && !maximizedSidePanel}
    value={side === "palette" ? layout.paletteWidth : layout.inspectorWidth} min={side === "palette" ? layout.paletteMinimumWidth : layout.inspectorMinimumWidth} max={side === "palette" ? 460 : 560}
    onPointerDown={event => layout.startSidePanelResize(side, event)} onKeyDown={event => layout.handleSidePanelResizeKeyDown(side, event)} />;
  const state = phoneWidth ? { "data-phone": true, "data-sheet": sheet ?? undefined } : {
    "data-palette": !palette ? "none" : layout.paletteCollapsed ? "collapsed" : "open", "data-inspector": layout.inspectorCollapsed ? "collapsed" : "open",
    "data-maximized": maximizedSidePanel ?? undefined
  };

  return <div ref={setWorkspace} className="studio-editor-workspace" {...state}
    style={{ "--palette-width": `${layout.paletteWidth}px`, "--inspector-width": `${layout.inspectorWidth}px` } as React.CSSProperties}>
    {palette ? panel("palette", palette.title, <div className="studio-editor-panel-content">{palette.content}</div>) : null}
    {palette && !phoneWidth ? resizeHandle("palette", palette.title) : null}
    <section aria-label={canvasLabel}>{children}</section>
    {phoneWidth ? <div className="studio-editor-panel-bar">
      {palette ? <StudioButton variant="ghost" data-side="palette" onClick={() => openSheet("palette")}><Plus size={16} aria-hidden="true" />{palette.title}</StudioButton> : null}
      <StudioButton variant="ghost" data-side="inspector" onClick={() => openSheet("inspector")}><SlidersHorizontal size={16} aria-hidden="true" />{inspector.title}</StudioButton>
    </div> : resizeHandle("inspector", inspector.title)}
    {"tabs" in inspector ? panel("inspector", inspector.title, <PanelTabs {...inspector} />, inspector)
      : panel("inspector", inspector.title, <div className="studio-editor-panel-content">{inspector.content}</div>)}
  </div>;
}

function PanelTabs({ title, notice, tabs, activeTab, onSelectTab }: StudioEditorTabbedPanel) {
  const baseId = useId();
  const visited = useVisited(activeTab);
  return <>
    {notice ? <div className="studio-editor-panel-notice">{notice}</div> : null}
    <StudioTabs tabs={tabs.map(({ id, label, count }) => ({ id, label, count }))} activeTab={activeTab} onSelect={onSelectTab} ariaLabel={title} baseId={baseId} compact />
    {tabs.map((tab, index) => <StudioTabPanel key={tab.id} baseId={baseId} index={index} hidden={tab.id !== activeTab} className="studio-editor-panel-content">
      {visited.has(tab.id) ? tab.content : null}
    </StudioTabPanel>)}
  </>;
}

/** An open menu, dialog or completion list uses Escape itself, also when it is rendered outside the panel. */
function isUnusedEscape(event: React.KeyboardEvent<HTMLElement>) {
  if (event.key !== "Escape" || event.defaultPrevented) return false;
  const target = event.target as Element;
  return event.currentTarget.contains(target) && !target.closest("[role='dialog'], [role='menu'], [role='listbox']");
}
