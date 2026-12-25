import { useEffect, useRef } from "react";

/** "Try again" and "Load more" can disappear once their load ends. Focus then goes to the first new row, the next retry or the results. */
export function useFocusAfterLoad(busy: boolean) {
  const retryRef = useRef<HTMLButtonElement>(null);
  const resultsRef = useRef<HTMLDivElement>(null);
  const requested = useRef<{ row: number; button: Element | null } | null>(null);
  useEffect(() => {
    if (busy || !requested.current) return;
    const { row, button } = requested.current;
    requested.current = null;
    // The user moved on. A quick load can end before the browser takes the focus from its disabled button.
    if (![null, document.body, button].includes(document.activeElement)) return;
    const added = row > 0 ? resultsRef.current?.querySelector<HTMLElement>(`tbody tr[tabindex]:nth-child(${row + 1})`) : null;
    (added ?? retryRef.current ?? resultsRef.current)?.focus();
  }, [busy]);
  return { retryRef, resultsRef, keepFocus: (row = 0) => { requested.current = { row, button: document.activeElement }; } };
}
