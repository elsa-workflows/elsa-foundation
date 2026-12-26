import { useCallback, useEffect, useState } from "react";
import { AlertCircle, RotateCcw, ScanSearch, Sparkles } from "lucide-react";
import { qualifyStudioBackendPath, useStudioTimeZone, type StudioEndpointContext, type StudioAssistantRegistry, type StudioWorkflowRunInputEditorContribution } from "@elsa-workflows/studio-sdk";
import { StudioButton } from "@elsa-workflows/studio-ui";
import { compareExecutablesByPublishedDate, formatExecutableRoot, formatExecutableSourceKind } from "../editor/editorHelpers";
import type { ExecutableRunState } from "../editor/editorTypes";
import { describeActivationSource, getPublicationSlotLifecycleSupport, listPublicationSlots, restorePublicationSlot, unpublishSlot, type PublicationSlot } from "../publishing/publishingApi";
import { createExecutableWorkflowRunFeedback, createExecutableWorkflowRunTarget, useExecutableWorkflowRun } from "../run-workflow/useExecutableWorkflowRun";
import { WorkflowRunInputDialog } from "../run-workflow/WorkflowRunInputDialog";
import { listExecutables } from "../runs/runtimeApi";
import { getDialogs } from "../shared/dialogs";
import { dispatchAiAction, findAiAction } from "../shared/editorListHelpers";
import { getNotifications, useNotificationGuard } from "../shared/notifications";
import { formatDate } from "../shared/workflowFormatting";
import type { WorkflowExecutableSummary } from "../workflow-model/workflowTypes";
import { ExecutableExportButton } from "./ExecutableExportButton";
import { ExecutableRunButton } from "./ExecutableRunButton";
import { CopyValueButton, ExecutableRunNotice, openExecutableInspector } from "./executableShared";
import { useExecutableArtifactDownload } from "./useExecutableArtifactExport";

export function WorkflowArtifactsPanel({ context, ai, runInputEditors, definitionId, definitionName, publishedArtifactId, onPublicationChanged }: {
  context: StudioEndpointContext;
  ai: StudioAssistantRegistry;
  runInputEditors: StudioWorkflowRunInputEditorContribution[];
  definitionId: string;
  definitionName: string;
  publishedArtifactId: string | null;
  onPublicationChanged(): Promise<void>;
}) {
  useStudioTimeZone();
  const [state, setState] = useState<"loading" | "ready" | "failed">("loading");
  const [error, setError] = useState("");
  const [status, setStatus] = useState("");
  const [lastRun, setLastRun] = useState<ExecutableRunState | null>(null);
  const [artifacts, setArtifacts] = useState<WorkflowExecutableSummary[]>([]);
  const [slots, setSlots] = useState<PublicationSlot[]>([]);
  const [slotsUnavailableReason, setSlotsUnavailableReason] = useState<string | null>(null);
  const [lifecycleSupport, setLifecycleSupport] = useState({ unpublish: false, restore: false });
  const explainExecutableAction = findAiAction(ai, "assistant.workflows.explain-executable");
  const executableRun = useExecutableWorkflowRun({
    context,
    ...createExecutableWorkflowRunFeedback({ setStatus, setLastRun, setError, nameOf: () => definitionName })
  });
  const artifactExport = useExecutableArtifactDownload({
    context,
    onExported: (fileName, _executable, canNotify) => { setError(""); setLastRun(null); setStatus(""); if (canNotify()) getNotifications().notify({ level: "success", title: `Exported ${fileName}` }); },
    onFailed: message => { setStatus(""); setLastRun(null); setError(message); }
  });

  const load = useCallback(async () => {
    setState("loading");
    setError("");
    try {
      const [executables, slotsView, lifecycle] = await Promise.all([
        listExecutables(context, { scope: "all", includeRetired: true }),
        listPublicationSlots(context, definitionId),
        getPublicationSlotLifecycleSupport(context)
      ]);
      const publicationSlots = slotsView.available ? slotsView.slots : [];
      const publicationArtifactIds = new Set(publicationSlots.flatMap(slot => slot.publication?.artifactId ? [slot.publication.artifactId] : []));
      setArtifacts(executables.filter(executable => publicationArtifactIds.has(executable.artifactId)).sort(compareExecutablesByPublishedDate));
      setSlots(publicationSlots);
      setSlotsUnavailableReason(slotsView.available ? null : slotsView.reason);
      setLifecycleSupport(lifecycle);
      setState("ready");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      setArtifacts([]);
      setSlots([]);
      setSlotsUnavailableReason(null);
      setState("failed");
    }
  }, [context, definitionId]);

  useEffect(() => {
    void load();
  }, [load, publishedArtifactId]);

  const explain = (artifact: WorkflowExecutableSummary) => {
    if (!explainExecutableAction) return;

    if (dispatchAiAction(ai, explainExecutableAction, artifact)) {
      setError("");
      setLastRun(null);
      setStatus(""); getNotifications().notify({ level: "success", title: `Sent ${artifact.artifactId} to the assistant` });
    }
  };

  const captureNotificationGuard = useNotificationGuard(context);
  const unpublish = async (slot: PublicationSlot) => {
    const canNotify = captureNotificationGuard();
    if (!(await getDialogs().confirm({ message: `Unpublish slot ${slot.slotName}? Existing workflow runs keep their pinned executable, but this slot will stop starting new runs.`, confirmLabel: "Unpublish", tone: "danger" }))) return;
    setStatus("");
    setLastRun(null);
    setError("");
    try {
      await unpublishSlot(context, definitionId, slot.slotName);
      if (canNotify()) getNotifications().notify({ level: "success", title: `Unpublished ${slot.slotName}` });
      await Promise.all([load(), onPublicationChanged()]);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const restore = async (slot: PublicationSlot) => {
    const canNotify = captureNotificationGuard();
    setStatus("");
    setLastRun(null);
    setError("");
    try {
      await restorePublicationSlot(context, definitionId, slot.slotName);
      if (canNotify()) getNotifications().notify({ level: "success", title: `Restored ${slot.slotName}` });
      await Promise.all([load(), onPublicationChanged()]);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const unavailableLifecycleCommands = [
    !lifecycleSupport.unpublish && slots.some(slot => slot.publication) ? "unpublish" : null,
    !lifecycleSupport.restore && slots.some(slot => !slot.activeActivationId) ? "restore" : null
  ].filter((command): command is string => Boolean(command));

  const openExecutablePage = () => {
    window.history.pushState({}, "", qualifyStudioBackendPath(`/workflows/executables?definition=${encodeURIComponent(definitionId)}`));
    window.dispatchEvent(new PopStateEvent("popstate"));
  };

  const markCopied = (label: string) => {
    setError("");
    setLastRun(null);
    setStatus(""); getNotifications().notify({ level: "success", title: `Copied ${label}` });
  };

  const markCopyFailed = (label: string) => {
    setStatus("");
    setLastRun(null);
    setError(`Could not copy ${label}.`);
  };

  return (
    <div className="wf-artifacts-panel">
      {executableRun.pending ? (
        <WorkflowRunInputDialog
          inputs={executableRun.pending.inputs}
          requiresCorrelationId={executableRun.pending.requiresCorrelationId}
          returnFocusTo={executableRun.pending.opener}
          editors={runInputEditors}
          onSubmit={(values, correlationId) => { void executableRun.confirm(values, correlationId); }}
          onCancel={executableRun.cancel}
        />
      ) : null}
      <div className="wf-artifacts-toolbar">
        <span>{artifacts.length} artifact{artifacts.length === 1 ? "" : "s"}</span>
        <StudioButton type="button" onClick={() => void Promise.all([load(), onPublicationChanged()])}><RotateCcw size={13} /> Refresh</StudioButton>
        <StudioButton type="button" onClick={openExecutablePage}>Open list</StudioButton>
      </div>
      {state === "failed" || error ? <div className="wf-alert compact"><AlertCircle size={14} /> {error}</div> : null}
      {status ? <ExecutableRunNotice status={status} run={lastRun} /> : null}
      {state === "loading" ? <p className="wf-muted">Loading artifacts...</p> : null}
      {state === "ready" && slots.length > 0 ? (
        <div className="wf-artifact-list" role="list" aria-label="Publication slots">
          {slots.map(slot => (
            <article className="wf-artifact-card" role="listitem" key={slot.slotName}>
              <div className="wf-artifact-card-heading">
                <strong>Slot {slot.slotName}</strong>
                <span className="wf-chip">{slot.publication?.status ?? (slot.activeActivationId ? "active" : "inactive")}</span>
              </div>
              {slot.publication ? (
                <p><code>{slot.publication.artifactId}</code></p>
              ) : slot.activeActivationId ? (
                <p className="wf-muted">Occupied by {describeActivationSource(slot)}, not by a Studio publication</p>
              ) : (
                <p className="wf-muted">No active publication</p>
              )}
              <div className="wf-row-actions">
                {/* Restore is offered for every inactive slot, not just ones known to have been published: Runtime
                    clears the activation source on deactivation, so Studio cannot tell which owner last held the
                    slot. The backend answers with a 404 (surfaced above as an error) when there is nothing to
                    restore. */}
                {!slot.activeActivationId ? (
                  <StudioButton type="button" aria-label={`Restore publication slot ${slot.slotName}`} disabled={!lifecycleSupport.restore} onClick={() => void restore(slot)}><RotateCcw size={13} /> Restore</StudioButton>
                ) : slot.publication ? (
                  <StudioButton type="button" aria-label={`Unpublish publication slot ${slot.slotName}`} disabled={!lifecycleSupport.unpublish} onClick={() => void unpublish(slot)}>Unpublish</StudioButton>
                ) : null}
              </div>
            </article>
          ))}
        </div>
      ) : null}
      {state === "ready" && unavailableLifecycleCommands.length ? (
        <p className="wf-muted" role="note">
          This backend does not advertise the publication slot {unavailableLifecycleCommands.join(" and ")} command{unavailableLifecycleCommands.length === 1 ? "" : "s"}. No fallback route is used.
        </p>
      ) : null}
      {state === "ready" && slotsUnavailableReason ? <p className="wf-muted" role="note">{slotsUnavailableReason}</p> : null}
      {state === "ready" && !slotsUnavailableReason && artifacts.length === 0 ? <p className="wf-muted">No published artifacts for this workflow yet.</p> : null}
      {state === "ready" && artifacts.length > 0 ? (
        <div className="wf-artifact-list" role="list" aria-label="Workflow artifacts">
          {artifacts.map(artifact => {
            const runTarget = createExecutableWorkflowRunTarget(artifact);
            return (
              <article className="wf-artifact-card" role="listitem" key={artifact.artifactId} data-active={artifact.artifactId === publishedArtifactId ? "true" : undefined}>
              <div className="wf-artifact-card-heading">
                <div>
                  <span className="wf-artifact-version">Version {artifact.artifactVersion}</span>
                  {artifact.artifactId === publishedArtifactId ? <span className="wf-chip">Latest publish</span> : null}
                </div>
                <span>{formatDate(artifact.publishedAt ?? artifact.createdAt)}</span>
              </div>
              <div className="wf-artifact-card-values">
                <span className="wf-cell-line">
                  <code title={artifact.artifactId}>{artifact.artifactId}</code>
                  <CopyValueButton scope={context} value={artifact.artifactId} ariaLabel={`Copy executable ID ${artifact.artifactId}`} copiedLabel="executable ID" onCopied={markCopied} onCopyFailed={markCopyFailed} />
                </span>
                <span className="wf-cell-line wf-cell-line-muted">
                  <code title={artifact.artifactHash}>{artifact.artifactHash}</code>
                  <CopyValueButton scope={context} value={artifact.artifactHash} ariaLabel={`Copy executable hash ${artifact.artifactHash}`} copiedLabel="executable hash" onCopied={markCopied} onCopyFailed={markCopyFailed} />
                </span>
              </div>
              <dl>
                <div><dt>Source</dt><dd>{formatExecutableSourceKind(artifact.sourceKind)} {artifact.sourceVersion ? `v${artifact.sourceVersion}` : ""}</dd></div>
                <div><dt>Root</dt><dd>{formatExecutableRoot(artifact)}</dd></div>
              </dl>
              <div className="wf-row-actions">
                <StudioButton type="button" aria-label={`Inspect executable ${artifact.artifactId}`} onClick={() => openExecutableInspector(artifact.artifactId)}><ScanSearch size={13} /> Inspect</StudioButton>
                <ExecutableRunButton
                  target={runTarget}
                  runningArtifactId={executableRun.runningArtifactId}
                  ariaLabel={`Run executable ${artifact.artifactId}`}
                  onRequest={executableRun.request}
                />
                {artifactExport.supported ? (
                  <ExecutableExportButton
                    executable={artifact}
                    exportingArtifactId={artifactExport.exportingArtifactId}
                    ariaLabel={`Export executable artifact ${artifact.artifactId}`}
                    onRequest={artifactExport.exportArtifact}
                  />
                ) : null}
                {explainExecutableAction ? <StudioButton type="button" onClick={() => explain(artifact)}><Sparkles size={13} /> Explain</StudioButton> : null}
              </div>
              </article>
            );
          })}
        </div>
      ) : null}
    </div>
  );
}
