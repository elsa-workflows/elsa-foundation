import React from "react";
import type { StudioStatusTone } from "../feedback/StatusChip";
import "./ActionCard.css";

export interface StudioActionCardProps {
  title: string;
  description?: React.ReactNode;
  icon?: React.ReactNode;
  /** A status, or `accent` to emphasise the card's action. */
  tone?: StudioStatusTone | "accent";
  footer?: React.ReactNode;
  href?: string;
  onClick?: React.MouseEventHandler<HTMLElement>;
  disabled?: boolean;
  className?: string;
  ariaLabel?: string;
  ariaDescribedBy?: string;
  buttonRef?: React.Ref<HTMLButtonElement>;
}

/**
 * Tactile action / summary card with a tinted icon badge, title, optional description,
 * and optional footer slot. Renders as an anchor when `href` is given, a button when
 * `onClick` is given without `href`, or an article container when non-interactive (for
 * cards whose `footer` carries its own controls, such as Settings › Features).
 */
export function StudioActionCard({
  title,
  description,
  icon,
  tone = "neutral",
  footer,
  href,
  onClick,
  disabled = false,
  className,
  ariaLabel,
  ariaDescribedBy,
  buttonRef
}: StudioActionCardProps) {
  const classes = ["studio-action-card", className].filter(Boolean).join(" ");
  const content = (
    <>
      <div className="studio-action-card-body">
        {icon ? (
          <span className="studio-action-card-icon" data-tone={tone} aria-hidden="true">
            {icon}
          </span>
        ) : null}
        <div className="studio-action-card-copy">
          <span className="studio-action-card-title">{title}</span>
          {description ? <span className="studio-action-card-description">{description}</span> : null}
        </div>
      </div>
      {footer ? <div className="studio-action-card-footer">{footer}</div> : null}
    </>
  );

  if (href && !disabled) {
    return (
      <a
        href={href}
        className={classes}
        data-interactive="true"
        data-tone={tone}
        aria-label={ariaLabel}
        aria-describedby={ariaDescribedBy}
        onClick={onClick}
      >
        {content}
      </a>
    );
  }

  if (onClick) {
    return (
      <button
        ref={buttonRef}
        type="button"
        className={classes}
        data-interactive="true"
        data-tone={tone}
        data-disabled={disabled ? "true" : undefined}
        aria-label={ariaLabel}
        aria-describedby={ariaDescribedBy}
        disabled={disabled}
        onClick={onClick}
      >
        {content}
      </button>
    );
  }

  return (
    <article
      className={classes}
      data-tone={tone}
      data-disabled={disabled ? "true" : undefined}
      aria-disabled={disabled ? "true" : undefined}
      aria-label={ariaLabel}
      aria-describedby={ariaDescribedBy}
    >
      {content}
    </article>
  );
}

export interface StudioActionCardGridProps extends React.ComponentPropsWithoutRef<"div"> {
  columns?: 2 | 3 | 4 | "auto";
  children: React.ReactNode;
}

/**
 * Equal-height responsive grid for `StudioActionCard` items.
 */
export function StudioActionCardGrid({
  columns = "auto",
  className,
  children,
  ...rest
}: StudioActionCardGridProps) {
  return (
    <div
      {...rest}
      className={["studio-action-card-grid", className].filter(Boolean).join(" ")}
      data-columns={columns === "auto" ? undefined : String(columns)}
    >
      {children}
    </div>
  );
}
