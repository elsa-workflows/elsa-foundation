import React, { useId, useRef, useState } from "react";
import { StudioButton } from "../forms/Button";
import "./OrganizeSidebar.css";

export interface StudioOrganizeItem {
  id: string;
  label: string;
  count?: number;
  dotColor?: string;
  selected?: boolean;
  onSelect(): void;
}

export interface StudioOrganizeSectionProps {
  title: string;
  actions?: React.ReactNode;
  items?: readonly StudioOrganizeItem[];
  /** Enables multi-selection semantics (`aria-multiselectable="true"`) on the section listbox, e.g. for tag filters. */
  multiSelect?: boolean;
  empty?: { label: string; action?: { label: string; onClick(): void } };
  children?: React.ReactNode;
  className?: string;
}

export interface StudioOrganizeSidebarProps extends React.ComponentPropsWithoutRef<"div"> {
  label?: string;
  children: React.ReactNode;
}

/**
 * Container for stacked collection organization sections (e.g. Folders + Tags).
 * Pairs cleanly with `StudioCollectionPage`'s responsive `aside` slot.
 */
export function StudioOrganizeSidebar({ label, className, children, role, ...rest }: StudioOrganizeSidebarProps) {
  const ariaLabel = (label ?? rest["aria-label"]) || undefined;
  const hasAccessibleName = Boolean(ariaLabel || rest["aria-labelledby"]);
  return (
    <div
      {...rest}
      role={role ?? (hasAccessibleName ? "region" : undefined)}
      className={["studio-organize-sidebar", className].filter(Boolean).join(" ")}
      aria-label={ariaLabel}
    >
      {children}
    </div>
  );
}

/**
 * One titled organization section with tracked uppercase micro-header, optional inline header
 * actions, keyboard-navigable selectable items (with optional color dots and tabular counts),
 * compact empty state, and custom children slot.
 */
export function StudioOrganizeSection({
  title,
  actions,
  items,
  multiSelect = false,
  empty,
  children,
  className
}: StudioOrganizeSectionProps) {
  const headingId = useId();
  const itemRefs = useRef<(HTMLButtonElement | null)[]>([]);
  itemRefs.current.length = items?.length ?? 0;
  const selectedIndex = items ? items.findIndex(item => item.selected) : -1;
  const [focusedIndex, setFocusedIndex] = useState<number | null>(null);
  const maxIndex = Math.max(0, (items?.length ?? 1) - 1);
  const tabStopIndex = focusedIndex !== null
    ? Math.min(focusedIndex, maxIndex)
    : selectedIndex >= 0 ? selectedIndex : 0;

  function focusAt(index: number) {
    if (!items || items.length === 0) return;
    const bounded = (index + items.length) % items.length;
    setFocusedIndex(bounded);
    itemRefs.current[bounded]?.focus();
  }

  return (
    <section
      className={["studio-organize-section", className].filter(Boolean).join(" ")}
      aria-labelledby={headingId}
    >
      <div className="studio-organize-section-header">
        <h3 id={headingId} className="studio-organize-section-title">{title}</h3>
        {actions ? <div className="studio-organize-section-actions">{actions}</div> : null}
      </div>

      {items && items.length > 0 ? (
        <div
          className="studio-organize-list"
          role="listbox"
          aria-labelledby={headingId}
          aria-multiselectable={multiSelect ? "true" : undefined}
          onBlur={event => {
            if (!event.currentTarget.contains(event.relatedTarget as Node | null)) {
              setFocusedIndex(null);
            }
          }}
          onKeyDown={event => {
            if (event.key === "ArrowDown") {
              event.preventDefault();
              focusAt(tabStopIndex + 1);
            } else if (event.key === "ArrowUp") {
              event.preventDefault();
              focusAt(tabStopIndex - 1);
            } else if (event.key === "Home") {
              event.preventDefault();
              focusAt(0);
            } else if (event.key === "End") {
              event.preventDefault();
              focusAt(items.length - 1);
            }
          }}
        >
          {items.map((item, index) => (
            <button
              key={item.id}
              ref={element => { itemRefs.current[index] = element; }}
              type="button"
              role="option"
              aria-selected={Boolean(item.selected)}
              tabIndex={index === tabStopIndex ? 0 : -1}
              className="studio-organize-item"
              onFocus={() => setFocusedIndex(index)}
              onClick={item.onSelect}
            >
              {item.dotColor ? (
                <span
                  className="studio-organize-item-dot"
                  style={{ backgroundColor: item.dotColor }}
                  aria-hidden="true"
                />
              ) : null}
              <span className="studio-organize-item-label">{item.label}</span>
              {item.count !== undefined ? (
                <span className="studio-organize-item-count">{item.count.toLocaleString()}</span>
              ) : null}
            </button>
          ))}
        </div>
      ) : empty ? (
        <div className="studio-organize-empty">
          <span className="studio-organize-empty-label">{empty.label}</span>
          {empty.action ? (
            <StudioButton variant="ghost" size="sm" onClick={empty.action.onClick}>
              {empty.action.label}
            </StudioButton>
          ) : null}
        </div>
      ) : null}

      {children}
    </section>
  );
}
