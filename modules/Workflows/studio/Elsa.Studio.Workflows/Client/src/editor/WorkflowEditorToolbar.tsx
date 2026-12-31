import "./WorkflowEditorToolbar.css";
import type { ReactNode } from "react";

export function WorkflowEditorToolbarFrame({ identity, metadata, actions, afterActions, className }: {
  identity: ReactNode;
  metadata: ReactNode;
  actions: ReactNode;
  afterActions?: ReactNode;
  className?: string;
}) {
  return (
    <header className={`wf-editor-top wf-editor-toolbar${className ? ` ${className}` : ""}`}>
      <div className="wf-editor-identity">{identity}</div>
      <div className="wf-editor-metadata">{metadata}</div>
      <div className="wf-editor-actions">{actions}</div>
      {afterActions}
    </header>
  );
}
