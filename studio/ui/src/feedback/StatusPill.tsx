import React from "react";
import type { StudioStatusTone } from "./StatusChip";

export interface StatusPillProps {
  tone?: StudioStatusTone;
  /** Renders a subtle 6px semantic indicator dot before the label. */
  dot?: boolean;
  children: React.ReactNode;
}

/**
 * Outlined pill tag. Distinct from the filled `StatusChip`: this is a low-emphasis,
 * transparent-fill label whose border and text pick up the tone's `-fg` colour, for
 * inline metadata (categories, counts, kinds) that shouldn't compete with a status
 * badge. Tone vocabulary is shared with `StatusChip`.
 */
export function StatusPill({
  tone = "neutral",
  dot = false,
  children
}: StatusPillProps) {
  return (
    <span className="studio-status-pill" data-tone={tone} data-dot={dot || undefined}>
      {dot ? <span className="studio-status-dot" aria-hidden="true" /> : null}
      {children}
    </span>
  );
}

export { StatusPill as StudioStatusPill };
