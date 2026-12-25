import { AlertCircle, X } from "lucide-react";
import type { WorkflowEditorError } from "../editor/editorTypes";
import { CopyValueButton } from "../executables/executableShared";

interface WorkflowErrorDetailProps {
  error: WorkflowEditorError;
  scope?: object | string;
  onCopied(label: string): void;
  onCopyFailed(label: string): void;
}

// The editor's surface-scoped error banner, which can be dismissed.
export function WorkflowAlert({ error, onDismiss, ...detail }: WorkflowErrorDetailProps & { onDismiss(): void }) {
  return (
    <div className="wf-alert wf-alert-detailed" role="alert">
      <AlertCircle size={16} className="wf-alert-icon" aria-hidden="true" />
      <div className="wf-alert-body">
        <p className="wf-alert-message">{error.message}</p>
        <WorkflowErrorDetail error={error} {...detail} />
      </div>
      <button type="button" className="wf-alert-dismiss" aria-label="Dismiss error" title="Dismiss" onClick={onDismiss}>
        <X size={14} aria-hidden="true" />
      </button>
    </div>
  );
}

// What the ProblemDetails adds to the message, with a copyable trace id so a failure can be found in the server logs.
export function WorkflowErrorDetail({ error, scope, onCopied, onCopyFailed }: WorkflowErrorDetailProps) {
  const detail = error.detail && error.detail !== error.message ? error.detail : null;
  const showStatus = typeof error.status === "number" && error.status > 0;

  return (
    <>
      {detail ? <p className="wf-alert-detail">{detail}</p> : null}
      {(showStatus || error.code || error.traceId) ? (
        <div className="wf-alert-meta">
          {error.code ? <span className="wf-alert-code">{error.code}</span> : null}
          {showStatus ? <span className="wf-alert-status">HTTP {error.status}</span> : null}
          {error.traceId ? (
            <span className="wf-alert-trace">
              <span className="wf-alert-trace-label">Trace</span>
              <code>{error.traceId}</code>
              <CopyValueButton
                scope={scope}
                value={error.traceId}
                ariaLabel="Copy trace id"
                copiedLabel="Trace id"
                onCopied={onCopied}
                onCopyFailed={onCopyFailed}
              />
            </span>
          ) : null}
        </div>
      ) : null}
    </>
  );
}
