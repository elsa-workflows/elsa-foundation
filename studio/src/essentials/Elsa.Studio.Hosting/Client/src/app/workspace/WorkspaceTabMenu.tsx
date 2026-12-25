import React, { useEffect, useId, useState } from "react";
import { ChevronDown } from "lucide-react";
import { AnchoredPopover, enabledMenuIndexes, focusIndexedItem, stepEnabledIndex } from "@elsa-workflows/studio-ui";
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
    <WorkspaceMenu anchorRef={buttonRef} open={open} label="All tabs" items={[
      ...tabs.map(tab => ({ id: `tab-${tab.id}`, label: `${tabLabel(tab)}${tab.guarded ? " (unsaved changes)" : ""}`, checked: tab.id === activeId, onSelect: () => onActivate(tab.id) })),
      { id: "new", label: "New tab", hint: workspaceShortcuts.newTab, onSelect: onNewTab },
      { id: "close", label: "Close tab", hint: workspaceShortcuts.closeTab, disabled: tabs.length === 1, onSelect: () => onClose(activeId) },
      { id: "close-others", label: "Close other tabs", disabled: tabs.every(tab => tab.id === activeId || tab.pinned), onSelect: () => onCloseOthers(activeId) },
      { id: "close-all", label: "Close all tabs", disabled: tabs.every(tab => tab.pinned), onSelect: onCloseAll }
    ]} onClose={() => {
      setOpen(false);
      buttonRef.current?.focus();
    }} />
  </>;
}

export interface WorkspaceMenuItem {
  id: string;
  label: string;
  hint?: string;
  checked?: boolean;
  disabled?: boolean;
  onSelect(): void;
}

export function WorkspaceMenu({ anchorRef, open, label, items, onClose }: { anchorRef: React.RefObject<HTMLElement | null>; open: boolean; label: string; items: WorkspaceMenuItem[]; onClose(): void }) {
  const menuId = useId();
  const enabled = enabledMenuIndexes(items.map(item => Boolean(item.disabled)));
  const initial = Math.max(0, items.findIndex(item => item.checked && !item.disabled));
  const [activeIndex, setActiveIndex] = useState(enabled.includes(initial) ? initial : enabled[0] ?? 0);

  useEffect(() => {
    if (open) setActiveIndex(enabled.includes(initial) ? initial : enabled[0] ?? 0);
    // Reset the roving item only when the menu opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);

  function focusItem(index: number) {
    setActiveIndex(index);
    focusIndexedItem(menuId, index);
  }

  return (
    <AnchoredPopover id={menuId} anchorRef={anchorRef} open={open} className="studio-overflow-menu-popover studio-workspace-menu" minWidth={220} maxHeight={360} onDismiss={onClose} onPositioned={() => focusIndexedItem(menuId, activeIndex)}>
      <div
        className="studio-overflow-menu-list"
        role="menu"
        aria-label={label}
        onKeyDown={event => {
          if (event.key === "Escape" || event.key === "Tab") {
            event.preventDefault();
            onClose();
          } else if (event.key === "ArrowDown") {
            event.preventDefault();
            focusItem(stepEnabledIndex(enabled, activeIndex, 1));
          } else if (event.key === "ArrowUp") {
            event.preventDefault();
            focusItem(stepEnabledIndex(enabled, activeIndex, -1));
          } else if (event.key === "Home") {
            event.preventDefault();
            focusItem(enabled[0] ?? 0);
          } else if (event.key === "End") {
            event.preventDefault();
            focusItem(enabled[enabled.length - 1] ?? 0);
          }
        }}
      >
        {items.map((item, index) => (
          <button
            key={item.id}
            id={`${menuId}-item-${index}`}
            type="button"
            role={item.checked === undefined ? "menuitem" : "menuitemradio"}
            aria-checked={item.checked === undefined ? undefined : item.checked}
            className="studio-overflow-menu-item studio-workspace-menu-item"
            disabled={item.disabled}
            tabIndex={index === activeIndex ? 0 : -1}
            onClick={() => {
              if (item.disabled) return;
              onClose();
              item.onSelect();
            }}
          >
            <span>{item.label}</span>
            {item.hint ? <kbd>{item.hint}</kbd> : null}
          </button>
        ))}
      </div>
    </AnchoredPopover>
  );
}
