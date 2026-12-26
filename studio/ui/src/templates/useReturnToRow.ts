import { useEffect, useRef, useState, type RefObject } from "react";

const openedItemKey = "elsa.studio.openedItem";
const openedItems = new Map<string, string>();

function rememberOpened(key: string) {
  window.history.replaceState({ ...window.history.state, [openedItemKey]: key }, "");
  openedItems.set(window.location.pathname, key);
}

/**
 * A breadcrumb leads back through a new history entry, which doesn't know the opened item yet. Call this right after
 * the breadcrumb changed the address, before the list renders.
 */
export function rememberOpenedAfterBreadcrumb() {
  const opened = openedItems.get(window.location.pathname);
  if (opened !== undefined) rememberOpened(opened);
}

function readOpened(): string | null {
  return window.history.state?.[openedItemKey] ?? null;
}

/**
 * Continues at the item that the user opened when they come back to the list with Back or a breadcrumb.
 * `StudioCollectionPage` does this itself. A page with its own `StudioDataGrid` passes the element around the grid and
 * the keys in row order, and calls the returned function right before it opens an item.
 */
export function useReturnToRow(resultsRef: RefObject<HTMLElement | null>, keys: readonly string[], loading: boolean) {
  const [opened] = useState(readOpened);
  const pending = useRef(opened !== null);
  const focusOnReturn = useRef<Element | null>(null);
  useEffect(() => {
    if (!pending.current) return;
    // Back leaves the focus on a control of the shell that was used last. Once it moves, the user is doing something else.
    focusOnReturn.current ??= document.activeElement;
    const index = keys.indexOf(opened!);
    if (index < 0 && loading) return;
    pending.current = false;
    if (document.activeElement === focusOnReturn.current) resultsRef.current?.querySelectorAll<HTMLElement>("tbody tr, [role='row'][data-studio-row-interactive]")[index]?.focus();
  });
  return rememberOpened;
}
