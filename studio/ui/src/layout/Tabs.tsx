import React, { useCallback, useId, useLayoutEffect, useRef } from "react";

export type StudioTabsVariant = "underline" | "segmented";

export interface StudioTabItem {
  id: string;
  label: string;
  disabled?: boolean;
  icon?: React.ReactNode;
  /** The number of items on the tab, also when it is 0. */
  count?: number;
  /** Link to a tabpanel index, or use `null` when the view has no tabpanel. */
  panelIndex?: number | null;
}

/**
 * Shared WAI-ARIA tablist keyboard handler. Returns an `onKeyDown` handler that implements the
 * authoring-practices roving-focus pattern for a horizontal tablist:
 *   - ArrowLeft / ArrowRight move (and activate) the previous / next enabled tab, wrapping around.
 *   - Home / End jump to the first / last enabled tab.
 * Focus follows selection ("selection follows focus"), which matches this app's automatic-activation
 * tablists. Callers own selection state; the hook just tells them which tab id to select next and
 * moves DOM focus onto the corresponding roving-tabindex button.
 *
 * `tabIds` must be in visual (DOM) order. `onSelect` is invoked with the id to activate.
 */
export function useTablistKeyboard(tabIds: string[], activeId: string, onSelect: (id: string) => void) {
  return useCallback(
    (event: React.KeyboardEvent<HTMLElement>) => {
      if (tabIds.length === 0) {
        return;
      }

      let nextIndex: number | null = null;
      const currentIndex = Math.max(0, tabIds.indexOf(activeId));

      switch (event.key) {
        case "ArrowRight":
        case "ArrowDown":
          nextIndex = (currentIndex + 1) % tabIds.length;
          break;
        case "ArrowLeft":
        case "ArrowUp":
          nextIndex = (currentIndex - 1 + tabIds.length) % tabIds.length;
          break;
        case "Home":
          nextIndex = 0;
          break;
        case "End":
          nextIndex = tabIds.length - 1;
          break;
        default:
          return;
      }

      event.preventDefault();
      const nextId = tabIds[nextIndex];
      onSelect(nextId);

      // Move DOM focus onto the newly-selected tab so roving tabindex stays consistent with selection.
      const tablist = event.currentTarget.closest('[role="tablist"]') ?? event.currentTarget;
      const nextTab = tablist.querySelector<HTMLElement>(`[data-tab-id="${cssEscape(nextId)}"]`);
      nextTab?.focus();
    },
    [tabIds, activeId, onSelect]
  );
}

/**
 * Build stable, linkable ids for a tab and its panel so `aria-controls` / `aria-labelledby` line up.
 *
 * Keyed on the tab's position, not its (arbitrary) id: sanitizing a raw id such as a file path with
 * `[^a-zA-Z0-9_-] -> "-"` is lossy, so two tabs whose ids differ only in punctuation (`a/b` vs `a.b`)
 * would collapse to the same DOM id and cross-wire their `aria-controls`/`aria-labelledby` linkage.
 * A `useId()`-scoped `baseId` keeps ids unique across tablists; the index keeps them unique within one.
 */
export function tabElementIds(baseId: string, index: number) {
  return { tabId: `${baseId}-tab-${index}`, panelId: `${baseId}-panel-${index}` };
}

function cssEscape(value: string) {
  const cssApi = typeof globalThis !== "undefined" ? (globalThis.CSS as { escape?: (v: string) => string } | undefined) : undefined;
  if (cssApi?.escape) {
    return cssApi.escape(value);
  }

  return value.replace(/["\\]/g, "\\$&");
}

export function StudioTabs({
  tabs,
  activeTab,
  onSelect,
  ariaLabel,
  baseId: providedBaseId,
  className,
  compact = false,
  variant = "underline"
}: {
  tabs: StudioTabItem[];
  activeTab: string;
  onSelect(tabId: string): void;
  ariaLabel?: string;
  /** Share with StudioTabPanel when callers compose the tab list and mounted panels separately. */
  baseId?: string;
  className?: string;
  /** Render a single-line, horizontally scrollable tab row and reveal its selected tab. */
  compact?: boolean;
  /** Standard tab visual presentation: underline (default) or segmented control. */
  variant?: StudioTabsVariant;
}) {
  const generatedBaseId = useId();
  const baseId = providedBaseId ?? generatedBaseId;
  const tabIds = tabs.filter(tab => !tab.disabled).map(tab => tab.id);
  const onKeyDown = useTablistKeyboard(tabIds, activeTab, onSelect);
  const tablistRef = useRef<HTMLDivElement>(null);

  useLayoutEffect(() => {
    const tablist = tablistRef.current;
    if (!compact || !tablist) return;

    const revealActiveTab = () => {
      const selectedTab = tablist.querySelector<HTMLElement>('[aria-selected="true"]');
      if (!selectedTab) return;
      const viewport = tablist.getBoundingClientRect();
      const tab = selectedTab.getBoundingClientRect();
      if (tab.left < viewport.left) tablist.scrollLeft += tab.left - viewport.left;
      else if (tab.right > viewport.right) tablist.scrollLeft += tab.right - viewport.right;
    };

    revealActiveTab();
    if (typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(revealActiveTab);
    observer.observe(tablist);
    return () => observer.disconnect();
  }, [activeTab, compact, tabs.length]);

  return (
    <div ref={tablistRef} className={["studio-tabs", compact ? "studio-tabs--compact" : "", className].filter(Boolean).join(" ")} data-variant={variant} role="tablist" aria-label={ariaLabel} onKeyDown={onKeyDown}>
      {tabs.map((tab, index) => {
        const isActive = tab.id === activeTab;
        const tabId = tabElementIds(baseId, index).tabId;
        const panelId = tab.panelIndex === null ? undefined : tabElementIds(baseId, tab.panelIndex ?? index).panelId;
        return (
          <button
            key={tab.id}
            id={tabId}
            data-tab-id={tab.id}
            type="button"
            role="tab"
            aria-selected={isActive}
            aria-controls={panelId}
            // Roving tabindex: only the active tab is in the sequential tab order; arrows reach the rest.
            tabIndex={isActive ? 0 : -1}
            className={isActive ? "active" : ""}
            aria-description={tab.count === undefined ? undefined : `${tab.count} ${tab.count === 1 ? "item" : "items"}`}
            title={tab.label}
            disabled={tab.disabled}
            onClick={() => onSelect(tab.id)}
          >
            {tab.icon ? <span className="studio-tab-icon" aria-hidden="true">{tab.icon}</span> : null}
            <span>{tab.label}</span>
            {tab.count === undefined ? null : <span className="studio-tab-count" aria-hidden="true">{tab.count}</span>}
          </button>
        );
      })}
    </div>
  );
}

/**
 * Optional wrapper that renders the `role="tabpanel"` region linked to a {@link StudioTabs} tab.
 * Pass the same `baseId`/`index` you would derive with {@link tabElementIds}; here we recompute the
 * ids from a shared `baseId` supplied by the caller so the linkage is explicit.
 */
export function StudioTabPanel({
  baseId,
  index,
  children,
  className,
  hidden = false
}: {
  baseId: string;
  index: number;
  children: React.ReactNode;
  className?: string;
  /** Keep panel state mounted while removing an inactive panel from layout and accessibility APIs. */
  hidden?: boolean;
}) {
  const ids = tabElementIds(baseId, index);
  return (
    <div id={ids.panelId} role="tabpanel" aria-labelledby={ids.tabId} tabIndex={0} className={className} hidden={hidden}>
      {children}
    </div>
  );
}
