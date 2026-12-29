/**
 * Moves focus onto a diagnostic's target and keeps it there while the target's pane settles.
 *
 * - Before focus lands (the pane is still hidden, so focus stays on the diagnostic's trigger) it retries.
 * - If the focused target is replaced (it disconnects and focus falls to the body), it focuses the replacement.
 * - It stops when the user moves focus to anything else, including a blank click while the target is still connected.
 *
 * Resolves true once focus lands, even when the user then moves it. A superseded request resolves false.
 */
export async function keepSettingFocus(initial: HTMLElement, read: () => HTMLElement | null, trigger: Element | null, isCurrent: () => boolean,
  options: { attempts?: number; settleTicks?: number; tickMs?: number } = {}): Promise<boolean> {
  const { attempts = 80, settleTicks = 8, tickMs = 25 } = options;
  let focused = initial;
  let landed = false;
  let settled = 0;
  for (let attempt = 0; attempt < attempts; attempt++) {
    if (!isCurrent()) return false;
    const active = document.activeElement;
    if (focused.isConnected && active === focused) {
      landed = true;
      if (++settled >= settleTicks) return true;
    } else {
      settled = 0;
      const replaced = !focused.isConnected && (active === null || active === document.body);
      const pending = !landed && focused.isConnected && active === trigger;
      if (!replaced && !pending) return landed;
      const next = read();
      if (next) {
        next.tabIndex = -1;
        next.focus();
        focused = next;
        if (document.activeElement === next) {
          landed = true;
          next.scrollIntoView?.({ block: "center" });
        }
      }
    }
    await new Promise<void>(resolve => window.setTimeout(resolve, tickMs));
  }
  return isCurrent() && focused.isConnected && document.activeElement === focused;
}
