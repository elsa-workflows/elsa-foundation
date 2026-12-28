import React from "react";
import { StudioAlert } from "../feedback/FeedbackStates";
import { StudioButton } from "../forms/Button";
import "./StickyActionBar.css";

export interface StudioStickyActionBarProps {
  visible: boolean;
  summary?: React.ReactNode;
  /** Optional save/action error rendered as a full-width danger alert inside the bar. */
  error?: React.ReactNode;
  onDiscard(): void;
  discardLabel?: string;
  discardDisabled?: boolean;
  primaryAction: {
    label: string;
    type?: "button" | "submit";
    busy?: boolean;
    disabled?: boolean;
    onClick?(): void;
  };
  /** Keeps the bar mounted when clean (e.g. inside `StudioDetailPage` forms so focus is not lost after save). */
  alwaysMount?: boolean;
  /** Keeps disabled buttons focusable via `aria-disabled` instead of native `disabled`. */
  keepFocusableWhenDisabled?: boolean;
  /** Semantic element for the bar container (default: `"div"`). */
  as?: "div" | "footer";
  /** Optional ref forwarded to the rendered bar element for height measurement. */
  barRef?: React.Ref<HTMLElement>;
  className?: string;
}

/**
 * Dirty-state bottom action bar for settings and bulk configuration pages
 * (e.g. Activity availability, Package feeds, Settings › Features).
 */
export function StudioStickyActionBar({
  visible,
  summary = "You have unsaved changes",
  error,
  onDiscard,
  discardLabel = "Discard",
  discardDisabled,
  primaryAction,
  alwaysMount = false,
  keepFocusableWhenDisabled = false,
  as = "div",
  barRef,
  className
}: StudioStickyActionBarProps) {
  const showBar = visible || alwaysMount;
  const isDiscardDisabled = Boolean(discardDisabled ?? primaryAction.busy);
  const isPrimaryDisabled = Boolean(primaryAction.disabled || primaryAction.busy);
  const Tag = as;
  const hasSummary = visible && summary !== "" && summary != null;

  return (
    <>
      {!alwaysMount ? (
        <span className="studio-sticky-action-bar-live" role="status" aria-live="polite" aria-atomic="true">
          {visible ? summary : ""}
        </span>
      ) : null}
      {showBar ? (
        <Tag
          ref={barRef as React.Ref<HTMLDivElement & HTMLElement>}
          className={["studio-sticky-action-bar", className].filter(Boolean).join(" ")}
          role={as === "footer" ? undefined : "region"}
          aria-label={as === "footer" ? undefined : "Unsaved changes"}
          data-dirty={visible ? "true" : undefined}
        >
          {error ? (
            <div className="studio-sticky-action-bar-error">
              <StudioAlert tone="danger">{error}</StudioAlert>
            </div>
          ) : null}
          <div className="studio-sticky-action-bar-summary">
            {hasSummary ? <span className="studio-sticky-action-bar-dot" aria-hidden="true" /> : null}
            <span
              className="studio-sticky-action-bar-text"
              role={alwaysMount ? "status" : undefined}
              aria-live={alwaysMount ? "polite" : undefined}
            >
              {visible ? summary : ""}
            </span>
          </div>
          <div className="studio-sticky-action-bar-actions">
            <StudioButton
              variant="default"
              disabled={!keepFocusableWhenDisabled && isDiscardDisabled}
              aria-disabled={keepFocusableWhenDisabled ? isDiscardDisabled : undefined}
              onClick={() => { if (!isDiscardDisabled) onDiscard(); }}
            >
              {discardLabel}
            </StudioButton>
            <StudioButton
              type={primaryAction.type ?? "button"}
              variant="primary"
              disabled={!keepFocusableWhenDisabled && isPrimaryDisabled}
              aria-disabled={keepFocusableWhenDisabled ? isPrimaryDisabled : undefined}
              aria-busy={primaryAction.busy || undefined}
              onClick={event => {
                if (isPrimaryDisabled) {
                  event.preventDefault();
                  return;
                }
                primaryAction.onClick?.();
              }}
            >
              {primaryAction.label}
            </StudioButton>
          </div>
        </Tag>
      ) : null}
    </>
  );
}
