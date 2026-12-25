import React from "react";
import { X } from "lucide-react";

export function WorkspaceNotice({ children, onDismiss }: { children: string; onDismiss(): void }) {
  return (
    <p className="studio-workspace-notice" role="status">
      <span>{children}</span>
      <button type="button" onClick={onDismiss} aria-label="Dismiss">
        <X size={13} aria-hidden="true" />
      </button>
    </p>
  );
}
