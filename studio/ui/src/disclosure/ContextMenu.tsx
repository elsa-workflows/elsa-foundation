import { useId, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { AnchoredPopover } from "../overlay/AnchoredPopover";
import { isAction, MenuItem } from "./MenuItem";
import { enabledMenuIndexes, focusIndexedItem, stepEnabledIndex } from "./menuNavigation";
import type { OverflowMenuItem } from "./types";

export interface ContextMenuProps {
  /** The element that the actions belong to, or the place of the pointer. */
  at: HTMLElement | { x: number; y: number };
  label: string;
  items: OverflowMenuItem[];
  /** Runs before the chosen action. */
  onClose(): void;
}

/**
 * The menu of a right-click, open as long as it is rendered. Listen to `contextmenu`: a browser also sends it for the
 * Menu key and Shift+F10. Offer every action in another place too, because a right-click is easy to miss.
 */
export function ContextMenu({ at, label, items, onClose }: ContextMenuProps) {
  const menuId = useId();
  const pointer = at instanceof HTMLElement ? null : at;
  const anchorRef = useRef<HTMLElement | null>(null);
  // Not in an effect: the popover measures its anchor in one that runs earlier.
  if (at instanceof HTMLElement) anchorRef.current = at;
  const openedFrom = useRef<Element | null>(null);
  const enabled = enabledMenuIndexes(items.map(item => !isAction(item) || Boolean(item.disabled)));
  const [activeIndex, setActiveIndex] = useState(() =>
    enabled.find(index => {
      const item = items[index];
      return isAction(item) && item.selection?.checked;
    }) ?? enabled[0] ?? 0);

  useLayoutEffect(() => { openedFrom.current = document.activeElement; }, []);

  function close() {
    if (openedFrom.current instanceof HTMLElement || openedFrom.current instanceof SVGElement) openedFrom.current.focus({ preventScroll: true });
    onClose();
  }

  return <>
    {pointer ? createPortal(<span ref={anchorRef} aria-hidden="true" style={{ position: "fixed", left: pointer.x, top: pointer.y, width: 1, height: 1, pointerEvents: "none" }} />, document.body) : null}
    <AnchoredPopover key={pointer ? `${pointer.x},${pointer.y}` : undefined} anchorRef={anchorRef} open gap={pointer ? 0 : undefined} minWidth={220} maxHeight={360}
      className="studio-overflow-menu-popover" onDismiss={onClose} onPositioned={() => enabled.length ? focusIndexedItem(menuId, activeIndex) : document.getElementById(menuId)?.focus()}>
      <div id={menuId} className="studio-overflow-menu-list" role="menu" tabIndex={-1} aria-label={label} onContextMenu={event => event.preventDefault()}
        onKeyDown={event => {
          // The keys belong to the menu, not to the item below it.
          event.stopPropagation();
          const target = event.key === "ArrowDown" ? stepEnabledIndex(enabled, activeIndex, 1)
            : event.key === "ArrowUp" ? stepEnabledIndex(enabled, activeIndex, -1)
              : event.key === "Home" ? enabled[0]
                : event.key === "End" ? enabled.at(-1) : undefined;
          if (event.key === "Escape" || event.key === "Tab") close();
          else if (target !== undefined) focusIndexedItem(menuId, target);
          else return;
          event.preventDefault();
        }}>
        {items.map((item, index) => <MenuItem key={isAction(item) ? item.id : index} id={`${menuId}-item-${index}`} item={item} active={index === activeIndex}
          onFocus={() => setActiveIndex(index)} onActivate={action => { close(); action.onSelect(); }} />)}
      </div>
    </AnchoredPopover>
  </>;
}
