import { useEffect, useRef, useState, type RefObject } from "react";

const openedItemKey = "elsa.studio.openedItem";
const openedItems = new Map<string, string>();
let returning = false;

/** Tells the list that opens next that the user comes back to it. A breadcrumb leads there through a new history entry, which doesn't know the item. */
export function returnToList() {
  returning = true;
}

function rememberOpened(key: string) {
  window.history.replaceState({ ...window.history.state, [openedItemKey]: key }, "");
  openedItems.set(window.location.pathname, key);
}

function readOpened(): string | null {
  const opened = returning ? openedItems.get(window.location.pathname) : undefined;
  returning = false;
  // From here on the entry knows the item, also for a page that first shows another list while it loads.
  if (opened !== undefined) rememberOpened(opened);
  return window.history.state?.[openedItemKey] ?? null;
}

/** Continues at the item that the user opened when they come back to the list with Back or a breadcrumb. */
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
    if (document.activeElement === focusOnReturn.current) resultsRef.current?.querySelectorAll<HTMLElement>("tbody tr")[index]?.focus();
  });
  return rememberOpened;
}
