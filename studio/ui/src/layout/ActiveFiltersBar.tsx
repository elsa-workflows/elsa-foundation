import React, { useLayoutEffect, useRef } from "react";
import { X } from "lucide-react";
import { StudioButton } from "../forms/Button";
import "./ActiveFiltersBar.css";

export interface StudioActiveFilterChip {
  id: string;
  label: string;
  onRemove(): void;
}

export type StudioFocusTarget = React.RefObject<HTMLElement | null> | (() => HTMLElement | null);

export interface StudioActiveFiltersBarProps extends Omit<React.ComponentPropsWithoutRef<"div">, "children"> {
  chips: readonly StudioActiveFilterChip[];
  onClearAll?(): void;
  clearAllLabel?: string;
  /**
   * Element to receive focus when removing the last chip or clicking Clear all.
   * When omitted, focus moves deterministically to the nearest preceding focusable control
   * (or the next focusable control if none precedes the bar).
   */
  restoreFocusTo?: StudioFocusTarget;
}

const FOCUSABLE_SELECTOR = [
  "button:not(:disabled)",
  "[href]",
  'input:not(:disabled):not([type="hidden"])',
  "select:not(:disabled)",
  "textarea:not(:disabled)",
  '[tabindex]:not([tabindex="-1"])'
].join(", ");

type PendingFocus =
  | { type: "index"; index: number; fallback: HTMLElement | null }
  | { type: "clear"; fallback: HTMLElement | null };

function resolveFocusTarget(target?: StudioFocusTarget): HTMLElement | null {
  if (!target) return null;
  const element = typeof target === "function" ? target() : target.current;
  return element && element.isConnected ? element : null;
}

function isFocusableCandidate(element: HTMLElement, bar: HTMLElement): boolean {
  if (bar.contains(element)) return false;
  if (element.hasAttribute("disabled") || element.getAttribute("aria-disabled") === "true") return false;
  if (element.hidden || element.closest("[hidden], [inert]")) return false;
  return true;
}

function findNearbyFocusable(bar: HTMLElement | null): HTMLElement | null {
  if (!bar) return null;
  let container: HTMLElement | null = bar.parentElement;
  while (container) {
    const candidates = [...container.querySelectorAll<HTMLElement>(FOCUSABLE_SELECTOR)]
      .filter(element => isFocusableCandidate(element, bar));
    if (candidates.length > 0) {
      const preceding = candidates.filter(
        element => (element.compareDocumentPosition(bar) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0
      );
      if (preceding.length > 0) return preceding[preceding.length - 1];
      const following = candidates.filter(
        element => (element.compareDocumentPosition(bar) & Node.DOCUMENT_POSITION_PRECEDING) !== 0
      );
      if (following.length > 0) return following[0];
    }
    if (container === document.body) break;
    container = container.parentElement;
  }
  return null;
}

/**
 * Displays active narrowing filters as removable chips with an optional Clear all action.
 * Renders nothing when no chips are present so idle toolbars stay uncluttered.
 */
export function StudioActiveFiltersBar({
  chips,
  onClearAll,
  clearAllLabel = "Clear all",
  restoreFocusTo,
  className,
  "aria-label": ariaLabel = "Active filters",
  ...rest
}: StudioActiveFiltersBarProps) {
  const barRef = useRef<HTMLDivElement>(null);
  const chipRefs = useRef<(HTMLButtonElement | null)[]>([]);
  const clearRef = useRef<HTMLButtonElement>(null);
  const pendingFocusRef = useRef<PendingFocus | null>(null);
  const restoreFocusToRef = useRef(restoreFocusTo);
  restoreFocusToRef.current = restoreFocusTo;

  chipRefs.current.length = chips.length;

  useLayoutEffect(() => {
    const pending = pendingFocusRef.current;
    if (!pending) return;
    pendingFocusRef.current = null;

    const active = document.activeElement;
    const focusInsideOrLost = !active || active === document.body || (barRef.current?.contains(active) ?? false);
    if (!focusInsideOrLost) return;

    if (pending.type === "index" && chips.length > 0) {
      const targetIndex = Math.min(pending.index, chips.length - 1);
      chipRefs.current[targetIndex]?.focus();
      return;
    }

    if (chips.length === 0) {
      const target = resolveFocusTarget(restoreFocusToRef.current)
        ?? (pending.fallback?.isConnected ? pending.fallback : null);
      target?.focus();
    }
  }, [chips]);

  useLayoutEffect(() => () => {
    const pending = pendingFocusRef.current;
    if (!pending) return;
    pendingFocusRef.current = null;

    const active = document.activeElement;
    const focusInsideOrLost = !active || active === document.body || (barRef.current?.contains(active) ?? false);
    if (!focusInsideOrLost) return;

    const target = resolveFocusTarget(restoreFocusToRef.current)
      ?? (pending.fallback?.isConnected ? pending.fallback : null);
    target?.focus();
  }, []);

  if (chips.length === 0) return null;

  function removeAt(index: number, chip: StudioActiveFilterChip) {
    if (document.activeElement === chipRefs.current[index]) {
      pendingFocusRef.current = {
        type: "index",
        index,
        fallback: resolveFocusTarget(restoreFocusToRef.current) ?? findNearbyFocusable(barRef.current)
      };
    }
    chip.onRemove();
  }

  function handleClearAll() {
    const active = document.activeElement;
    if (!active || active === document.body || active === clearRef.current || (barRef.current?.contains(active) ?? false)) {
      pendingFocusRef.current = {
        type: "clear",
        fallback: resolveFocusTarget(restoreFocusToRef.current) ?? findNearbyFocusable(barRef.current)
      };
    }
    onClearAll?.();
  }

  return (
    <div
      ref={barRef}
      {...rest}
      className={["studio-active-filters", className].filter(Boolean).join(" ")}
      role="group"
      aria-label={ariaLabel}
    >
      <div className="studio-active-filters-list">
        {chips.map((chip, index) => (
          <span key={chip.id} className="studio-active-filter-chip">
            <span className="studio-active-filter-chip-label">{chip.label}</span>
            <button
              ref={element => { chipRefs.current[index] = element; }}
              type="button"
              className="studio-active-filter-chip-remove"
              aria-label={`Remove ${chip.label}`}
              onClick={() => removeAt(index, chip)}
              onKeyDown={event => {
                if (event.key === "Backspace" || event.key === "Delete") {
                  event.preventDefault();
                  removeAt(index, chip);
                }
              }}
            >
              <X size={12} aria-hidden="true" />
            </button>
          </span>
        ))}
      </div>
      {onClearAll ? (
        <StudioButton
          ref={clearRef}
          variant="ghost"
          size="sm"
          className="studio-active-filters-clear"
          onClick={handleClearAll}
        >
          {clearAllLabel}
        </StudioButton>
      ) : null}
    </div>
  );
}
