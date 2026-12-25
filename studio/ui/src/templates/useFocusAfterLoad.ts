import { useEffect, useRef, type FocusEvent } from "react";

/**
 * Keeps the keyboard focus in the page. "Try again" and "Load more" can disappear once their load ends. Focus then goes to the first new row if rows take focus, the next retry, the button that is still there or the results.
 */
export function useFocusAfterLoad(busy: boolean, itemCount = 0) {
  const retryRef = useRef<HTMLButtonElement>(null);
  const resultsRef = useRef<HTMLDivElement>(null);
  const requested = useRef<{ row: number; button: HTMLElement | null } | null>(null);
  useEffect(() => {
    if (busy || !requested.current) return;
    const { row, button } = requested.current;
    requested.current = null;
    // The user moved on. A quick load can end before the browser takes the focus from its disabled button.
    if (!([null, document.body, button] as (Element | null)[]).includes(document.activeElement)) return;
    const added = row > 0 ? resultsRef.current?.querySelector<HTMLElement>(`tbody tr[tabindex]:nth-child(${row + 1})`) : null;
    (added ?? retryRef.current ?? (button?.isConnected ? button : resultsRef.current))?.focus();
    // A page that already has the next items adds them without becoming busy.
  }, [busy, itemCount]);
  // An action can remove or disable the row or button that has the focus, and the keyboard would start again at the top of the page.
  const focused = useRef<Element | null>(null);
  useEffect(() => {
    const last = focused.current;
    if (requested.current || !last || last.isConnected && !last.matches(":disabled")) return;
    // A form that is being saved gives the focus back itself.
    if (last.closest("fieldset:disabled")) return;
    if (document.activeElement === document.body || document.activeElement === last) resultsRef.current?.focus({ preventScroll: true });
  });
  return { retryRef, resultsRef, onFocus: (event: FocusEvent) => {
    // A dialog opened from here reports its focus here too, but looks after it itself.
    if (event.currentTarget.contains(event.target)) focused.current = event.target;
  }, keepFocus: (row = 0) => { requested.current = { row, button: document.activeElement as HTMLElement | null }; } };
}
