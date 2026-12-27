import React from "react";

export type StudioStatusTone = "neutral" | "success" | "warning" | "danger" | "accent";

export interface StatusChipProps {
  tone?: StudioStatusTone;
  /** Renders a subtle 6px semantic indicator dot before the label. */
  dot?: boolean;
  children: React.ReactNode;
}

export function StatusChip({
  tone = "neutral",
  dot = false,
  children
}: StatusChipProps) {
  return (
    <span className="studio-status-chip" data-tone={tone} data-dot={dot || undefined}>
      {dot ? <span className="studio-status-dot" aria-hidden="true" /> : null}
      {children}
    </span>
  );
}

export { StatusChip as StudioStatusChip };
