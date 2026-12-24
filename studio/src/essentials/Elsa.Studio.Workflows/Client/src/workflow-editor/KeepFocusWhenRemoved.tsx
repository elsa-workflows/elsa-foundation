import { useLayoutEffect, useRef } from "react";

/**
 * Render just before a menu, under the same condition. When the menu goes away while its trigger or its open popup
 * has focus (its run was cancelled, ended or was refreshed), focus moves to the fallback instead of the page body.
 */
export function KeepFocusWhenRemoved({ owns, fallback }: { owns(trigger: Element): boolean; fallback(): HTMLElement | null }) {
  const latest = useRef({ owns, fallback });
  latest.current = { owns, fallback };
  // A layout cleanup runs before React removes the sibling menu after it, while the menu still holds focus.
  useLayoutEffect(() => () => {
    const active = document.activeElement;
    if (!active || !holdsFocus(active, latest.current.owns)) return;
    const { fallback: target } = latest.current;
    queueMicrotask(() => {
      const current = document.activeElement;
      const element = target();
      if ((!current || current === document.body) && element?.isConnected) element.focus();
    });
  }, []);
  return null;
}

/** The focused element is the menu's trigger, or sits in the popup the trigger controls. */
function holdsFocus(active: Element, owns: (trigger: Element) => boolean) {
  if (owns(active)) return true;
  const popup = active.closest("[role='menu']");
  if (!popup?.id) return false;
  const trigger = Array.from(document.querySelectorAll("[aria-controls]")).find(element => element.getAttribute("aria-controls") === popup.id);
  return trigger !== undefined && owns(trigger);
}
