import React, { useEffect, useRef, useState } from "react";
import { Pin, Plus, X } from "lucide-react";
import { WorkspaceMenu, tabLabel, workspaceShortcuts, type WorkspaceMenuItem, type WorkspaceTabView } from "./WorkspaceTabMenu";
import "./workspace.css";

export interface WorkspaceTabStripProps {
  tabs: WorkspaceTabView[];
  activeId: string;
  onActivate(id: string): void;
  onClose(id: string): void;
  onCloseOthers(id: string): void;
  onCloseAll(): void;
  onNewTab(): void;
  onPin(id: string, pinned: boolean): void;
  onMove(id: string, toIndex: number): void;
}

export function workspaceTabDomId(baseId: string, tabId: string) {
  return `${baseId}-tab-${tabId}`;
}

export function workspacePanelDomId(baseId: string, tabId: string) {
  return `${baseId}-panel-${tabId}`;
}

function scrollTabIntoView(tablist: HTMLElement, tab: HTMLElement) {
  const tabBox = tab.getBoundingClientRect();
  const listBox = tablist.getBoundingClientRect();
  if (tabBox.left < listBox.left) tablist.scrollLeft += tabBox.left - listBox.left;
  else if (tabBox.right > listBox.right) tablist.scrollLeft += Math.ceil(tabBox.right - listBox.right);
}

export function WorkspaceTabStrip({ baseId, tabs, activeId, onActivate, onClose, onCloseOthers, onCloseAll, onNewTab, onPin, onMove }: WorkspaceTabStripProps & { baseId: string }) {
  const [focusedId, setFocusedId] = useState(activeId);
  const [menuTabId, setMenuTabId] = useState<string | null>(null);
  const [dragId, setDragId] = useState<string | null>(null);
  const tabRefs = useRef(new Map<string, HTMLElement>());
  const menuAnchorRef = useRef<HTMLElement | null>(null);

  useEffect(() => {
    setFocusedId(activeId);
    const tab = tabRefs.current.get(activeId);
    const tablist = tab?.closest<HTMLElement>(".studio-workspace-tablist");
    if (!tab || !tablist) return;
    let cancelled = false;
    const run = () => {
      if (cancelled || !tab.isConnected) return;
      // Arrow keys can move focus without selecting a tab. Keep that focus visible on reflow.
      const focusedTab = document.activeElement?.closest("[role='tab'][tabindex='0']")?.parentElement;
      scrollTabIntoView(tablist, focusedTab?.parentElement === tablist ? focusedTab : tab);
    };
    scrollTabIntoView(tablist, tab);
    const frame = requestAnimationFrame(run);
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(run);
    observer?.observe(tab);
    observer?.observe(tablist);
    window.addEventListener("resize", run);
    void document.fonts?.ready?.then(run);
    return () => {
      cancelled = true;
      cancelAnimationFrame(frame);
      observer?.disconnect();
      window.removeEventListener("resize", run);
    };
  }, [activeId]);

  useEffect(() => {
    if (!tabs.some(tab => tab.id === focusedId)) setFocusedId(activeId);
  }, [activeId, focusedId, tabs]);

  function focusTab(id: string) {
    setFocusedId(id);
    tabRefs.current.get(id)?.querySelector<HTMLElement>('[role="tab"]')?.focus();
  }

  function openTabMenu(id: string) {
    menuAnchorRef.current = tabRefs.current.get(id) ?? null;
    setMenuTabId(id);
  }

  function onTabKeyDown(event: React.KeyboardEvent<HTMLButtonElement>, tab: WorkspaceTabView, index: number) {
    const ids = tabs.map(candidate => candidate.id);
    if (event.altKey && event.shiftKey && (event.key === "ArrowLeft" || event.key === "ArrowRight")) {
      event.preventDefault();
      onMove(tab.id, index + (event.key === "ArrowLeft" ? -1 : 1));
      return;
    }
    switch (event.key) {
      case "ArrowRight":
        event.preventDefault();
        focusTab(ids[(index + 1) % ids.length]);
        return;
      case "ArrowLeft":
        event.preventDefault();
        focusTab(ids[(index - 1 + ids.length) % ids.length]);
        return;
      case "Home":
        event.preventDefault();
        focusTab(ids[0]);
        return;
      case "End":
        event.preventDefault();
        focusTab(ids[ids.length - 1]);
        return;
      case "Delete":
        event.preventDefault();
        onClose(tab.id);
        return;
      case "ContextMenu":
        event.preventDefault();
        openTabMenu(tab.id);
        return;
      case "F10":
        if (event.shiftKey) {
          event.preventDefault();
          openTabMenu(tab.id);
        }
        return;
    }
  }

  const menuTab = tabs.find(tab => tab.id === menuTabId);
  const menuTabIndex = menuTab ? tabs.indexOf(menuTab) : -1;
  const groupBounds = menuTab ? tabs.filter(tab => tab.pinned === menuTab.pinned) : [];
  const menuItems: WorkspaceMenuItem[] = menuTab ? [
    { id: "pin", label: menuTab.pinned ? "Unpin tab" : "Pin tab", hint: workspaceShortcuts.pinTab, onSelect: () => onPin(menuTab.id, !menuTab.pinned) },
    { id: "move-left", label: "Move left", hint: "Alt+Shift+←", disabled: groupBounds[0]?.id === menuTab.id, onSelect: () => onMove(menuTab.id, menuTabIndex - 1) },
    { id: "move-right", label: "Move right", hint: "Alt+Shift+→", disabled: groupBounds[groupBounds.length - 1]?.id === menuTab.id, onSelect: () => onMove(menuTab.id, menuTabIndex + 1) },
    { id: "close", label: "Close tab", hint: workspaceShortcuts.closeTab, onSelect: () => onClose(menuTab.id) },
    { id: "close-others", label: "Close other tabs", disabled: tabs.every(tab => tab.id === menuTab.id || tab.pinned), onSelect: () => onCloseOthers(menuTab.id) },
    { id: "close-all", label: "Close all tabs", disabled: tabs.every(tab => tab.pinned), onSelect: onCloseAll }
  ] : [];

  return (
    <div className="studio-workspace-tabs">
      <div className="studio-workspace-tablist" role="tablist" aria-label="Open screens">
        {tabs.map((tab, index) => {
          const active = tab.id === activeId;
          const label = tabLabel(tab);
          return (
            <div
              key={tab.id}
              ref={element => { if (element) tabRefs.current.set(tab.id, element); else tabRefs.current.delete(tab.id); }}
              role="presentation"
              className="studio-workspace-tab"
              data-active={active ? "true" : undefined}
              data-pinned={tab.pinned ? "true" : undefined}
              data-dragging={dragId === tab.id ? "true" : undefined}
              draggable
              onDragStart={event => {
                setDragId(tab.id);
                event.dataTransfer.effectAllowed = "move";
                event.dataTransfer.setData("text/plain", label);
              }}
              onDragEnd={() => setDragId(null)}
              onDragOver={event => {
                if (dragId && dragId !== tab.id) event.preventDefault();
              }}
              onDrop={event => {
                event.preventDefault();
                if (dragId && dragId !== tab.id) onMove(dragId, index);
                setDragId(null);
              }}
              onContextMenu={event => {
                event.preventDefault();
                openTabMenu(tab.id);
              }}
            >
              <button
                type="button"
                role="tab"
                id={workspaceTabDomId(baseId, tab.id)}
                data-tab-id={tab.id}
                aria-selected={active}
                aria-controls={workspacePanelDomId(baseId, tab.id)}
                aria-label={`${label}${tab.pinned ? ", pinned" : ""}${tab.guarded ? ", unsaved changes" : ""}`}
                aria-describedby={`${baseId}-tab-help`}
                title={label}
                tabIndex={tab.id === focusedId ? 0 : -1}
                className="studio-workspace-tab-button"
                onClick={() => onActivate(tab.id)}
                onFocus={() => setFocusedId(tab.id)}
                onAuxClick={event => {
                  if (event.button !== 1 || tab.pinned) return;
                  event.preventDefault();
                  onClose(tab.id);
                }}
                onKeyDown={event => onTabKeyDown(event, tab, index)}
              >
                <span className="studio-workspace-tab-icon" aria-hidden="true">{tab.icon}</span>
                <span className="studio-workspace-tab-title">{tab.title}</span>
                {tab.detail ? <span className="studio-workspace-tab-detail">{tab.detail}</span> : null}
                {tab.guarded ? <span className="studio-workspace-tab-unsaved" aria-hidden="true" /> : null}
                {tab.pinned ? <Pin className="studio-workspace-tab-pin" size={12} aria-hidden="true" /> : null}
              </button>
              {tab.pinned ? null : (
                // Pointer shortcut only: a tablist may contain only tabs, so keyboard and screen-reader
                // users close a tab with Delete or from its menu (Shift+F10), as its description says.
                <button
                  type="button"
                  className="studio-workspace-tab-close"
                  tabIndex={-1}
                  aria-hidden="true"
                  aria-label={`Close ${label}`}
                  title={`Close (${workspaceShortcuts.closeTab})`}
                  onClick={() => onClose(tab.id)}
                >
                  <X size={13} aria-hidden="true" />
                </button>
              )}
            </div>
          );
        })}
      </div>
      <span id={`${baseId}-tab-help`} hidden>Delete closes the tab. Shift+F10 opens tab actions.</span>
      <button type="button" className="studio-workspace-tab-action studio-workspace-tab-new" aria-label="New tab" title={`New tab (${workspaceShortcuts.newTab}). Alt-click a link to open it in a tab.`} onClick={onNewTab}>
        <Plus size={15} aria-hidden="true" />
      </button>
      <WorkspaceMenu
        anchorRef={menuAnchorRef}
        open={menuTab !== undefined}
        label={menuTab ? `Actions for ${tabLabel(menuTab)}` : ""}
        items={menuItems}
        onClose={() => {
          setMenuTabId(null);
          if (menuTab) focusTab(menuTab.id);
        }}
      />
    </div>
  );
}
