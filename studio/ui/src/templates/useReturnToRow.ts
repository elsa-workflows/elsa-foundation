import { useEffect, useRef, useState, type RefObject } from "react";

const openedItemKey = "elsa.studio.openedItem";
// A breadcrumb leads back through a new history entry, which doesn't know the item.
let lastOpened: { path: string; key: string } | null = null;

function rememberOpened(key: string) {
  window.history.replaceState({ ...window.history.state, [openedItemKey]: key }, "");
  lastOpened = { path: window.location.pathname, key };
}

function readOpened(): string | null {
  return window.history.state?.[openedItemKey] ?? (lastOpened?.path === window.location.pathname ? lastOpened.key : null);
}

/** Continues at the item that the user opened when they come back to the list with Back or a breadcrumb. */
export function useReturnToRow(resultsRef: RefObject<HTMLElement | null>, keys: readonly string[], loading: boolean) {
  const [opened] = useState(readOpened);
  const pending = useRef(opened !== null);
  useEffect(() => { lastOpened = null; }, []);
  useEffect(() => {
    if (!pending.current) return;
    const index = keys.indexOf(opened!);
    if (index < 0 && loading) return;
    pending.current = false;
    const row = resultsRef.current?.querySelectorAll<HTMLElement>("tbody tr")[index];
    // The page has the focus since it opened, unless the user already moved on.
    if (row && document.activeElement?.contains(row)) row.focus();
  });
  return rememberOpened;
}
