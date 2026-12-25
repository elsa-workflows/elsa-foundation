import "./WorkflowEditorToolbar.css";
import { createContext, type ReactNode } from "react";
import { AlertTriangle, Check, LoaderCircle, Network, Redo2, Undo2 } from "lucide-react";

export const WorkflowCanvasToolsHostContext = createContext<HTMLElement | null>(null);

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

export function WorkflowEditorSaveStatus({ status, saving, success, attention }: {
  status: string;
  saving: boolean;
  success?: boolean;
  attention?: boolean;
}) {
  const pending = saving || /^(Autosaving|Saving|Preparing|Starting|Exporting|Promoting|Publishing)/.test(status);
  const needsAttention = attention ?? /offline|conflict|failed|failure|error|unavailable|can't|cannot|could not|couldn't/i.test(status);
  const isSuccess = success ?? (!pending && !needsAttention);

  return (
    <span className="wf-editor-save-status" role="status" aria-live="polite" aria-atomic="true" title={status || undefined} data-pending={pending || undefined} data-attention={needsAttention || undefined}>
      {status ? <>
        {pending ? <LoaderCircle size={12} aria-hidden="true" /> : isSuccess ? <Check size={12} aria-hidden="true" /> : needsAttention ? <AlertTriangle size={12} aria-hidden="true" /> : null}
        <span>{status}</span>
      </> : null}
    </span>
  );
}

export function WorkflowCanvasCommandBar({
  canUndo,
  canRedo,
  canAutoLayout,
  onUndo,
  onRedo,
  onAutoLayout,
  canvasToolsSlot,
  ariaLabel = "Canvas tools",
  undoLabel = "Undo",
  redoLabel = "Redo",
  autoLayoutLabel = "Auto-layout",
  undoTitle = "Undo (Ctrl+Z)",
  redoTitle = "Redo (Ctrl+Shift+Z)",
  autoLayoutTitle = "Auto-layout the canvas"
}: {
  canUndo: boolean;
  canRedo: boolean;
  canAutoLayout: boolean;
  onUndo(): void;
  onRedo(): void;
  onAutoLayout(): void;
  canvasToolsSlot?: (element: HTMLElement | null) => void;
  ariaLabel?: string;
  undoLabel?: string;
  redoLabel?: string;
  autoLayoutLabel?: string;
  undoTitle?: string;
  redoTitle?: string;
  autoLayoutTitle?: string;
}) {
  return (
    <div className="wf-canvas-tools" role="group" aria-label={ariaLabel}>
      <button type="button" className="wf-icon-button" aria-label={undoLabel} title={undoTitle} disabled={!canUndo} onClick={onUndo}><Undo2 size={16} /></button>
      <button type="button" className="wf-icon-button" aria-label={redoLabel} title={redoTitle} disabled={!canRedo} onClick={onRedo}><Redo2 size={16} /></button>
      <button type="button" className="wf-icon-button" aria-label={autoLayoutLabel} title={autoLayoutTitle} disabled={!canAutoLayout} onClick={onAutoLayout}><Network size={16} /></button>
      <span ref={canvasToolsSlot} className="wf-canvas-tools-slot" />
    </div>
  );
}
