import React, { useState } from "react";
import { ChevronDown } from "lucide-react";
import { ContextMenu } from "@elsa-workflows/studio-ui";
import "./workspace.css";

export interface WorkspaceTabView {
  id: string;
  title: string;
  detail?: string;
  icon: React.ReactNode;
  pinned: boolean;
  /** The tab went to the background holding unsaved or pending work. */
  guarded: boolean;
}

export const workspaceShortcuts = {
  newTab: "Alt+Shift+T",
  closeTab: "Alt+Shift+W",
  nextTab: "Alt+Shift+]",
  previousTab: "Alt+Shift+[",
  pinTab: "Alt+Shift+P"
} as const;

export function tabLabel(tab: WorkspaceTabView) {
  return tab.detail ? `${tab.title} · ${tab.detail}` : tab.title;
}

export interface WorkspaceTabMenuProps {
  buttonRef: React.RefObject<HTMLButtonElement | null>;
  tabs: WorkspaceTabView[];
  activeId: string;
  onActivate(id: string): void;
  onNewTab(): void;
  onClose(id: string): void;
  onCloseOthers(id: string): void;
  onCloseAll(): void;
}

/** Lists the open tabs in the top bar, where it is also available when there is no strip. */
export function WorkspaceTabMenu({ buttonRef, tabs, activeId, onActivate, onNewTab, onClose, onCloseOthers, onCloseAll }: WorkspaceTabMenuProps) {
  const [open, setOpen] = useState(false);
  return <>
    <button ref={buttonRef} type="button" className="studio-workspace-tab-menu" aria-label={`All tabs (${tabs.length})`} title="All tabs"
      aria-haspopup="menu" aria-expanded={open} onClick={() => setOpen(current => !current)}>
      <span aria-hidden="true">{tabs.length}</span>
      <ChevronDown size={14} aria-hidden="true" />
    </button>
    {open && buttonRef.current ? <ContextMenu at={buttonRef.current} label="All tabs" items={[
      ...tabs.map(tab => ({ id: `tab-${tab.id}`, label: `${tabLabel(tab)}${tab.guarded ? " (unsaved changes)" : ""}`, selection: { type: "radio" as const, checked: tab.id === activeId }, onSelect: () => onActivate(tab.id) })),
      { id: "new", label: "New tab", shortcut: workspaceShortcuts.newTab, onSelect: onNewTab },
      { id: "close", label: "Close tab", shortcut: workspaceShortcuts.closeTab, disabled: tabs.length === 1, onSelect: () => onClose(activeId) },
      { id: "close-others", label: "Close other tabs", disabled: tabs.every(tab => tab.id === activeId || tab.pinned), onSelect: () => onCloseOthers(activeId) },
      { id: "close-all", label: "Close all tabs", disabled: tabs.every(tab => tab.pinned), onSelect: onCloseAll }
    ]} onClose={() => {
      setOpen(false);
      buttonRef.current?.focus();
    }} /> : null}
  </>;
}
