import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { qualifyStudioBackendPath } from "@elsa-workflows/studio-sdk";
import React from "react";
import { StudioAlert } from "@elsa-workflows/studio-ui";
import { StudioLink } from "../shared/StudioLink";
import { useNotificationGuard } from "../shared/notifications";
import { Check, Copy } from "lucide-react";
import type { WorkflowExecutableReference } from "../workflow-model/workflowTypes";
import { formatDate } from "../shared/workflowFormatting";
import type { ExecutableRunState } from "../editor/editorTypes";
import { copyTextToClipboard, formatReferenceScope, getExecutableReferenceStatus } from "../editor/editorHelpers";

export const executablePath = (artifactId: string) => `/workflows/executables/${encodeURIComponent(artifactId)}`;

export function openExecutableInspector(artifactId: string) {
  window.history.pushState({}, "", qualifyStudioBackendPath(executablePath(artifactId)));
  window.dispatchEvent(new PopStateEvent("popstate"));
}

export function ExecutableRunNotice({ status, run }: { status: string; run: ExecutableRunState | null }) {
  return <StudioAlert tone={run?.severity === "error" ? "danger" : "info"}>
    {status}{run?.workflowExecutionId ? <>. <StudioLink href={`/workflows/instances/${encodeURIComponent(run.workflowExecutionId)}`}>Open run</StudioLink></> : null}
  </StudioAlert>;
}

export function CopyValueButton({ value, ariaLabel, copiedLabel, textLabel, onCopied, onCopyFailed, scope }: { scope?: object | string; value: string | null | undefined; ariaLabel: string; copiedLabel: string; textLabel?: string; onCopied(label: string): void; onCopyFailed(label: string): void }) {
  const copyScope = React.useMemo(() => ({ scope, value, copiedLabel }), [scope, value, copiedLabel]);
  const captureNotificationGuard = useNotificationGuard(copyScope);
  if (!value) return null;

  const copy = async (event: React.MouseEvent<HTMLButtonElement>) => {
    event.preventDefault();
    event.stopPropagation();
    const canNotify = captureNotificationGuard();
    try {
      await copyTextToClipboard(value);
      if (canNotify()) onCopied(copiedLabel);
    } catch {
      if (canNotify()) onCopyFailed(copiedLabel);
    }
  };

  return (
    <button type="button" className="wf-copy-button" aria-label={ariaLabel} title={ariaLabel} onClick={event => void copy(event)}>
      <Copy size={12} />
      {textLabel ? <span>{textLabel}</span> : null}
    </button>
  );
}

// The source references of an executable. `onSelect` shows the executable as another reference laid it out.
export function ExecutableReferenceList({ references, activeReferenceId, onSelect, definitionNames, ariaLabel = "Source references" }: {
  references: WorkflowExecutableReference[];
  activeReferenceId?: string | null;
  definitionNames?: ReadonlyMap<string, string>;
  onSelect?(reference: WorkflowExecutableReference): void;
  ariaLabel?: string;
}) {
  useStudioTimeZone();
  if (references.length === 0) return <p className="wf-muted">No source references.</p>;

  return (
    <ul className="wf-reference-list" aria-label={ariaLabel}>
      {references.map(reference => {
        const status = getExecutableReferenceStatus(reference);
        const active = reference.sourceReferenceId === activeReferenceId;
        const displayName = (reference.definitionId && definitionNames?.get(reference.definitionId)) || reference.definitionId || "Untitled workflow";
        const datedAt = reference.publishedAt || reference.createdAt;
        const selectLabel = `Show ${displayName} version ${reference.artifactVersion}`;
        const body = (
          <>
            <strong className="wf-reference-origin">{displayName}</strong>
            <span className="wf-reference-collection">
              <span>
                <span className="wf-reference-collection-label">Version</span>
                <span className="wf-identity-cell">{reference.artifactVersion}</span>
              </span>
              <span>
                <span className="wf-reference-collection-label">Scope</span>
                <span className="wf-identity-cell">
                  <span className={`wf-chip wf-reference-scope-${reference.scope.toLowerCase()}`}>{formatReferenceScope(reference.scope)}</span>
                  {status !== "live" ? <span className="wf-chip wf-reference-retired">{status === "retired" ? "Retired" : "Expired"}</span> : null}
                  {active ? <span className="wf-chip">Shown</span> : null}
                </span>
              </span>
              {datedAt ? (
                <span>
                  <span className="wf-reference-collection-label">{reference.publishedAt ? "Published" : "Created"}</span>
                  <span className="wf-identity-cell">{formatDate(datedAt)}</span>
                </span>
              ) : null}
              {reference.expiresAt ? (
                <span>
                  <span className="wf-reference-collection-label">Expires</span>
                  <span className="wf-identity-cell">{formatDate(reference.expiresAt)}</span>
                </span>
              ) : null}
              {reference.deletedReason ? (
                <span>
                  <span className="wf-reference-collection-label">Reason</span>
                  <span className="wf-identity-cell">{reference.deletedReason}</span>
                </span>
              ) : null}
            </span>
          </>
        );

        return (
          <li key={reference.sourceReferenceId} className="wf-reference-item" data-active={active ? "true" : undefined}>
            {onSelect ? (
              <button type="button" className="wf-reference-select" aria-label={selectLabel} onClick={() => onSelect(reference)}>
                {body}
              </button>
            ) : (
              <span className="wf-reference-select">{body}</span>
            )}
          </li>
        );
      })}
    </ul>
  );
}
