import { useStudioTimeZone, formatStudioDate } from "@elsa-workflows/studio-sdk";
import { typeAllowsNull } from "../workflow-model/typeNullability";
import { StatusChip, StudioButton, StudioDialog, StudioDialogFooter, StudioField, type StudioStatusTone } from "@elsa-workflows/studio-ui";
import {
  useCallback,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
  type Dispatch,
  type SetStateAction
} from "react";
import {
  AlertCircle,
  ChevronRight,
  CircleStop,
  ExternalLink,
} from "lucide-react";
import {
  StudioHttpError,
  type StudioActivityDiagnostic,
  type StudioActivityDiagnosticFocusResult,
  type StudioExpressionEditorContribution,
  type StudioEndpointContext,
  type StudioWorkflowRunInputEditorContribution
} from "@elsa-workflows/studio-sdk";
import type {
  ActivityDefinitionDraftView,
  ActivityDefinitionVersionView,
  ActivityOutputContract,
  ActivityDraftValidationView
} from "./activityDefinitionTypes";
import {
  cancelActivityDraftTestRun,
  getActivityDraftTestRun,
  getActivityDraftTestRunByIdempotencyKey,
  getActivityVersionTestRunByIdempotencyKey,
  startActivityDraftTestRun,
  startActivityVersionTestRun,
  type ActivityDraftTestRunView,
  type PublishedActivityTestRunResultStatus
} from "../publishing/publishingApi";
import {
  activityTestRunActivityUrl,
  activityTestRunExecutableUrl,
  activityTestRunWorkflowUrl,
  classifyActivityTestRun,
  isTerminalActivityTestRun,
  parseActivityTestRunInputs,
  shortenActivityTestRunIdentifier,
  toWorkflowRunInput,
  type ActivityTestRunInputDraft,
  type ActivityTestRunStage
} from "./activityDefinitionTestRuns";
import { ActivityDiagnosticList } from "./ActivityDefinitionDiagnosticsPanel";
import { observeActivityDefinitions } from "./activityDefinitionObservability";
import { getActivityExecutionInspection } from "../runs/runtimeApi";
import type { ActivityExecutionInspection, ActivityExecutionInspectionValueSnapshot } from "../workflow-model/workflowTypes";
import { runtimeValueContextId, RuntimeCapturedValue, RuntimeValueEvidenceCard, RuntimeValueEvidenceResolutionProvider } from "../runs/activities/RuntimeValueEvidence";
import { WorkflowRunInputField } from "../run-workflow/WorkflowRunInputDialog";
import { CopyValueButton } from "../executables/executableShared";
import { StudioLink } from "../shared/StudioLink";
import { ApiCapabilityUnavailableError, ApiCapabilityVersionMismatchError } from "../shared/capabilities";

type PreparationPhase = "saving" | "validating" | "ready" | "failed";
type DispatchPhase = "idle" | "dispatching" | "reconciling" | "tracking" | "cancelling";

/** One start as it is sent. Sending it again with the same key never starts a second run. */
interface TestRunStart {
  idempotencyKey: string;
  revision: number;
  inputs: ReturnType<typeof parseActivityTestRunInputs>["inputs"];
}

export interface PreparedActivityTestRunRevision {
  revision: number;
  validation: ActivityDraftValidationView;
}

export function ActivityDefinitionTestRunDialog({
  context,
  draft,
  sourceVersion = null,
  publishedRunAvailability = null,
  definitionLabel,
  inputEditors,
  prepareExactRevision,
  onFocusDiagnostic,
  onClose,
  restoreFocus,
  onOpenRun
}: {
  context: StudioEndpointContext;
  draft: ActivityDefinitionDraftView;
  sourceVersion?: Pick<ActivityDefinitionVersionView, "versionId" | "version" | "publishedAt"> | null;
  publishedRunAvailability?: "unavailable" | "unverified" | null;
  definitionLabel: string;
  inputEditors: StudioWorkflowRunInputEditorContribution[];
  expressionEditors: StudioExpressionEditorContribution[];
  prepareExactRevision(onPhase: (phase: "saving" | "validating") => void): Promise<PreparedActivityTestRunRevision | null>;
  onFocusDiagnostic(diagnostic: StudioActivityDiagnostic, trigger: HTMLButtonElement): Promise<StudioActivityDiagnosticFocusResult>;
  onClose(): void;
  restoreFocus?(): void;
  onOpenRun(path: string): void;
}) {

  const titleId = useId();
  const pollTimerRef = useRef<number | null>(null);
  const prepareExactRevisionRef = useRef(prepareExactRevision);
  const preparationTaskRef = useRef<Promise<PreparedActivityTestRunRevision | null> | null>(null);
  const preparationPhaseRef = useRef<PreparationPhase>("saving");
  const preparationListenerRef = useRef<((phase: "saving" | "validating") => void) | null>(null);
  const [preparation, setPreparation] = useState<PreparationPhase>("saving");
  const [prepared, setPrepared] = useState<PreparedActivityTestRunRevision | null>(null);
  const [dispatchPhase, setDispatchPhase] = useState<DispatchPhase>("idle");
  const [inputDrafts, setInputDrafts] = useState<Record<string, ActivityTestRunInputDraft>>({});
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [failedEditorKeys, setFailedEditorKeys] = useState<Set<string>>(() => new Set());
  const [currentRun, setCurrentRun] = useState<ActivityDraftTestRunView | null>(null);
  const [evidenceHistory, setEvidenceHistory] = useState<ActivityDraftTestRunView[]>([]);
  /** A start without a receipt yet. `failedOnServer`: the server did answer, with a failure, so sending it again won't help. */
  const [unansweredStart, setUnansweredStart] = useState<(TestRunStart & { failedOnServer: boolean }) | null>(null);
  const [reconciledAfterAcceptance, setReconciledAfterAcceptance] = useState(false);
  const [operationError, setOperationError] = useState("");
  const blocksClose = dispatchPhase === "dispatching" ||
    dispatchPhase === "reconciling" ||
    dispatchPhase === "cancelling";
  const contractInputs = useMemo(
    () => [...draft.contract.inputs].sort((left, right) =>
      (left.order ?? 0) - (right.order ?? 0) ||
      left.referenceKey.localeCompare(right.referenceKey)),
    [draft.contract.inputs]);

  useEffect(() => {
    if (sourceVersion) {
      const result = {
        revision: 0,
        validation: {
          draftId: sourceVersion.versionId,
          revision: 0,
          isValid: true,
          validatedAt: sourceVersion.publishedAt,
          diagnostics: []
        }
      } satisfies PreparedActivityTestRunRevision;
      preparationTaskRef.current = Promise.resolve(result);
      preparationPhaseRef.current = "ready";
      setPrepared(result);
      setPreparation("ready");
      return;
    }
    let active = true;
    const listener = (phase: "saving" | "validating") => {
      if (active) setPreparation(phase);
    };
    preparationListenerRef.current = listener;
    setPreparation(preparationPhaseRef.current);
    preparationTaskRef.current ??= prepareExactRevisionRef.current(phase => {
      preparationPhaseRef.current = phase;
      preparationListenerRef.current?.(phase);
    });
    void preparationTaskRef.current.then(result => {
      if (!active) return;
      if (!result) {
        setPreparation("failed");
        return;
      }
      setPrepared(result);
      setPreparation("ready");
    }, () => {
      if (active) setPreparation("failed");
    });
    return () => {
      active = false;
      if (preparationListenerRef.current === listener) preparationListenerRef.current = null;
    };
  }, [sourceVersion]);

  useEffect(() => () => {
    if (pollTimerRef.current !== null) window.clearTimeout(pollTimerRef.current);
  }, []);

  const recordRun = useCallback((view: ActivityDraftTestRunView) => {
    setCurrentRun(view);
    setEvidenceHistory(current => {
      const withoutCurrent = current.filter(item => item.testRunId !== view.testRunId);
      return [view, ...withoutCurrent].slice(0, 5);
    });
    setDispatchPhase("tracking");
    observeActivityDefinitions({
      event: "test-run",
      surface: "editor",
      outcome: observationOutcome(classifyActivityTestRun(view))
    });
  }, []);

  const send = useCallback(async ({ idempotencyKey, revision, inputs }: TestRunStart) => {
    try {
      const view = sourceVersion
        ? await startActivityVersionTestRun(context, sourceVersion.versionId, { idempotencyKey, inputs })
        : await startActivityDraftTestRun(context, draft.draftId, { expectedRevision: revision, idempotencyKey, inputs });
      setUnansweredStart(null);
      setOperationError("");
      recordRun(view);
    } catch (error) {
      // Nothing was sent, so there is no receipt to look up.
      if (error instanceof ApiCapabilityUnavailableError || error instanceof ApiCapabilityVersionMismatchError) {
        setUnansweredStart(null);
        setDispatchPhase("idle");
        setOperationError(sourceVersion
          ? "Published-version Test Run is no longer available on this server. Restart Workbench with the current Foundation build and reload Studio. No Runtime execution was started."
          : "This server cannot run a draft. Publish the activity and test the published version instead. No Runtime execution was started.");
        return;
      }
      if (error instanceof StudioHttpError && error.status < 500) {
        setUnansweredStart(null);
        setDispatchPhase("idle");
        setOperationError(dispatchRejectionDescription(error.status, Boolean(sourceVersion)));
        observeActivityDefinitions({ event: "test-run", surface: "editor", outcome: "dispatch-rejected" });
        return;
      }
      setDispatchPhase("reconciling");
      // A new object, so a start that got lost once more is looked up once more.
      setUnansweredStart({ idempotencyKey, inputs, revision, failedOnServer: error instanceof StudioHttpError });
      setOperationError("The dispatch response was ambiguous. Studio is reconciling the durable receipt with the same idempotency key; it will not create a duplicate run.");
      observeActivityDefinitions({ event: "test-run", surface: "editor", outcome: "reconciling" });
    }
  }, [context, draft.draftId, recordRun, sourceVersion]);

  useEffect(() => {
    if (!unansweredStart) return;
    let active = true;
    const reconcile = async () => {
      try {
        const view = sourceVersion
          ? await getActivityVersionTestRunByIdempotencyKey(context, sourceVersion.versionId, unansweredStart.idempotencyKey)
          : await getActivityDraftTestRunByIdempotencyKey(context, draft.draftId, unansweredStart.idempotencyKey);
        if (!active) return;
        setUnansweredStart(null);
        setOperationError("");
        recordRun(view);
      } catch (error) {
        if (!active) return;
        // Waiting for a receipt that the server doesn't have would never end.
        const noReceipt = error instanceof StudioHttpError && error.status === 404;
        if (noReceipt && unansweredStart.failedOnServer) {
          setUnansweredStart(null);
          setDispatchPhase("idle");
          setOperationError("The server failed to start this Test Run and has no record of it. Try again, or check the server log.");
          return;
        }
        if (!noReceipt) {
          setOperationError("Runtime acknowledgement remains unavailable. Studio is reconciling the durable receipt.");
        }
        pollTimerRef.current = window.setTimeout(() => void (noReceipt ? send(unansweredStart) : reconcile()), 900);
      }
    };
    void reconcile();
    return () => {
      active = false;
      if (pollTimerRef.current !== null) window.clearTimeout(pollTimerRef.current);
    };
  }, [context, draft.draftId, recordRun, send, sourceVersion, unansweredStart]);

  const stage = currentRun
    ? classifyActivityTestRun(currentRun, reconciledAfterAcceptance)
    : null;

  const runFinished = stage !== null && (currentRun?.resultStatus
    ? currentRun.resultStatus !== "Pending"
    : isTerminalActivityTestRun(stage));

  useEffect(() => {
    if (!currentRun || !stage || runFinished) return;
    let active = true;
    pollTimerRef.current = window.setTimeout(async () => {
      try {
        const next = await getActivityDraftTestRun(context, currentRun.testRunId);
        if (!active) return;
        if (classifyActivityTestRun(currentRun) === "accepted") {
          setReconciledAfterAcceptance(true);
        }
        setOperationError("");
        recordRun(next);
      } catch {
        if (!active) return;
        setOperationError("The latest run data is temporarily unavailable. Studio will keep reconciling this Test Run.");
        pollTimerRef.current = window.setTimeout(() => {
          setCurrentRun(current => current ? { ...current } : current);
        }, 900);
      }
    }, 900);
    return () => {
      active = false;
      if (pollTimerRef.current !== null) window.clearTimeout(pollTimerRef.current);
    };
  }, [context, currentRun, recordRun, runFinished, stage]);

  const dispatch = async () => {
    if (!prepared?.validation.isValid || dispatchPhase === "dispatching" || dispatchPhase === "reconciling") return;
    const parsed = parseActivityTestRunInputs(
      contractInputs,
      inputDrafts,
      inputEditors,
      failedEditorKeys);
    const contributionFailureKeys = Object.keys(parsed.contributionFailures ?? {});
    if (contributionFailureKeys.length > 0) {
      setFailedEditorKeys(current => new Set([...current, ...contributionFailureKeys]));
      setErrors({
        ...parsed.errors,
        ...Object.fromEntries(contributionFailureKeys.map(key => [
          key,
          `${parsed.errors[key] ?? "The contributed input editor could not prepare this value."} Use the standard input control and retry.`
        ]))
      });
      return;
    }
    setErrors(parsed.errors);
    if (Object.keys(parsed.errors).length > 0) return;

    setDispatchPhase("dispatching");
    setOperationError("");
    setReconciledAfterAcceptance(false);
    observeActivityDefinitions({ event: "test-run", surface: "editor", outcome: "dispatching" });
    await send({
      idempotencyKey: `activity-test-run-${crypto.randomUUID()}`,
      revision: prepared.revision,
      inputs: parsed.inputs
    });
  };

  const cancel = async () => {
    if (!currentRun || dispatchPhase === "cancelling") return;
    setDispatchPhase("cancelling");
    setOperationError("");
    try {
      recordRun(await cancelActivityDraftTestRun(context, currentRun.testRunId));
    } catch {
      setDispatchPhase("tracking");
      setOperationError("Cancellation acknowledgement is unavailable. The current run data remains authoritative.");
    }
  };

  const validation = publishedRunAvailability ? undefined : prepared?.validation;
  const busy = blocksClose;
  const confirmLabel = runFinished && !sourceVersion ? "Run again" :
    runFinished || (!currentRun && validation?.isValid)
      ? dispatchPhase === "dispatching" ? "Starting…" : dispatchPhase === "reconciling" ? "Reconciling…" : currentRun ? "Run again" : "Run test"
      : undefined;

  return (
    <StudioDialog open size="wide" className="ad-test-run-dialog wf-tokens" title={`Test run: ${definitionLabel}`} onClose={onClose}
      closeLabel="Close Test Run" dismissDisabled={busy}
      onCloseAutoFocus={restoreFocus ? event => { event.preventDefault(); restoreFocus(); } : undefined}
      description={sourceVersion ? `Runs published version ${sourceVersion.version}. It does not use or change any draft.` : `Runs draft revision ${prepared?.revision ?? draft.revision} without publishing.`}>

        <div className="ad-test-run-body">
          {publishedRunAvailability ? (
            <section className="ad-historical-contract ad-test-run-rejection" role="alert">
              <p>{publishedRunAvailability === "unavailable"
                ? "This server does not advertise published Test Run dispatch and receipt lookup. Restart Workbench with the current Foundation build, then reload Studio. No inputs were entered and no Runtime execution was started."
                : "Studio could not verify published Test Run support. Check that the Workbench server is reachable, then reload Studio. No inputs were entered and no Runtime execution was started."}</p>
            </section>
          ) : null}
          {preparation !== "ready" ? (
            <section className="ad-historical-contract ad-test-run-preparation" role={preparation === "failed" ? "alert" : "status"} aria-live="polite">
              <strong>{preparationLabel(preparation)}</strong>
              {preparation === "failed" ? <p>{preparationDescription(preparation)}</p> : null}
            </section>
          ) : null}

          {validation && !validation.isValid ? (
            <section className="ad-historical-contract ad-test-run-rejection" aria-labelledby={`${titleId}-validation`}>
              <h3 id={`${titleId}-validation`}><AlertCircle size={17} aria-hidden /> Draft validation rejected revision {validation.revision}</h3>
              <p>Correct the shared structured Diagnostics before dispatch. No Runtime request was sent.</p>
              <ActivityDiagnosticList
                diagnostics={validation.diagnostics}
                label="Test Run validation diagnostics"
                onFocus={async (diagnostic, trigger) => {
                  onClose();
                  await nextFrame();
                  return onFocusDiagnostic(diagnostic, trigger);
                }}
              />
            </section>
          ) : null}

          {validation?.isValid && !currentRun ? (
            <section className="ad-historical-contract ad-test-run-inputs" aria-labelledby={`${titleId}-inputs`}>
              <div className="ad-section-heading-row ad-test-run-section-heading">
                <h3 id={`${titleId}-inputs`}>Inputs</h3>
              </div>
              {contractInputs.length === 0 ? (
                <p className="ad-dialog-note">This Activity Definition declares no public inputs.</p>
              ) : contractInputs.map(contractInput => {
                const input = toWorkflowRunInput(contractInput);
                const value = inputDrafts[input.referenceKey] ?? { presence: "Absent", draft: "" };
                const inputError = errors[input.referenceKey];
                return (
                  <div className="ad-form-grid ad-test-run-input" key={input.referenceKey}>
                    <StudioField
                      className="ad-dialog-field"
                      label={input.displayName || input.name}
                      error={value.presence === "Value" ? undefined : inputError}
                      errorRole="alert"
                    >
                      <select
                        aria-label={input.displayName || input.name}
                        value={value.presence}
                        disabled={busy}
                        onChange={event => {
                          const presence = event.currentTarget.value as ActivityTestRunInputDraft["presence"];
                          setInputDrafts(current => ({
                            ...current,
                            [input.referenceKey]: { ...value, presence }
                          }));
                          clearError(setErrors, input.referenceKey);
                        }}
                      >
                        <option value="Absent">{contractInput.default ? "Use default" : "Omit"}</option>
                        <option value="Null" disabled={!typeAllowsNull(contractInput.type)}>Send null</option>
                        <option value="Value">Enter a value</option>
                      </select>
                    </StudioField>
                    {value.presence === "Value" ? (
                      <WorkflowRunInputField
                        input={input}
                        editors={failedEditorKeys.has(input.referenceKey) ? [] : inputEditors}
                        value={value.draft}
                        error={inputError}
                        disabled={busy}
                        onEditorFailure={() => {
                          setFailedEditorKeys(current => new Set(current).add(input.referenceKey));
                          setErrors(current => ({
                            ...current,
                            [input.referenceKey]: `The ${input.displayName || input.name} editor failed. Use the standard input control.`
                          }));
                        }}
                        onChange={next => {
                          setInputDrafts(current => ({
                            ...current,
                            [input.referenceKey]: { presence: "Value", draft: next }
                          }));
                          clearError(setErrors, input.referenceKey);
                        }}
                      />
                    ) : null}
                  </div>
                );
              })}
            </section>
          ) : null}

          {currentRun && stage ? (
            <ActivityTestRunEvidence
              key={currentRun.testRunId}
              context={context}
              sourceVersion={sourceVersion}
              outputContract={draft.contract.outputs}
              view={currentRun}
              stage={stage}
              dispatchPhase={dispatchPhase}
              history={evidenceHistory}
              onOpenRun={onOpenRun}
            />
          ) : null}

          {operationError ? <p className="ad-inline-error ad-test-run-operation-error" role="alert">{operationError}</p> : null}
        </div>

        <StudioDialogFooter
          confirmType="button"
          leading={currentRun?.cancellation.capabilityAdvertised && currentRun.cancellation.available && stage && !runFinished ?
            <StudioButton onClick={() => void cancel()} disabled={busy}><CircleStop size={16} aria-hidden /> {dispatchPhase === "cancelling" ? "Requesting cancellation…" : "Cancel Test Run"}</StudioButton> : null}
          onCancel={onClose} cancelDisabled={busy} cancelLabel="Close"
          confirmLabel={confirmLabel} confirmDisabled={busy} onConfirm={() => void dispatch()}
        />
    </StudioDialog>
  );
}

function ActivityTestRunEvidence({
  context,
  sourceVersion,
  outputContract,
  view,
  stage,
  dispatchPhase,
  history,
  onOpenRun
}: {
  context: StudioEndpointContext;
  sourceVersion: Pick<ActivityDefinitionVersionView, "versionId" | "version" | "publishedAt"> | null;
  outputContract: ActivityOutputContract[];
  view: ActivityDraftTestRunView;
  stage: ActivityTestRunStage;
  dispatchPhase: DispatchPhase;
  history: ActivityDraftTestRunView[];
  onOpenRun(path: string): void;
}) {

  const copy = stageCopy(stage, Boolean(sourceVersion));
  // A draft receipt without a committed result falls back to the inspection evidence below.
  const resultStatus = sourceVersion ? publishedResultForVersion(view, sourceVersion.versionId) : view.resultStatus ? committedResult(view) : null;
  const resultDescription = resultStatus && resultStatus !== "Available"
    ? publishedResultDescriptions[resultStatus]
    : null;
  const committedOutputs = resultStatus === "Available" ? Object.entries(view.outputs ?? {}) : [];
  const resultTitleId = useId();
  const [detailsOpen, setDetailsOpen] = useState(false);
  const [copyStatus, setCopyStatus] = useState("");
  const markCopied = (label: string) => setCopyStatus(`Copied ${label}.`);
  const markCopyFailed = (label: string) => setCopyStatus(`Could not copy ${label}.`);
  const executableUrl = activityTestRunExecutableUrl(view);
  const activityExecutionId = view.outerActivityExecutionId ?? null;
  const workflowExecutionId = view.workflowExecutionId;
  const inspectionIdentity = JSON.stringify([runtimeValueContextId(context), workflowExecutionId, activityExecutionId, view.status, view.updatedAt]);
  const [inspectionState, setInspectionState] = useState<{
    identity: string;
    status: "loading" | "ready" | "failed" | "unavailable";
    inspection?: ActivityExecutionInspection;
  } | null>(null);
  const currentInspection = inspectionState?.identity === inspectionIdentity ? inspectionState : null;
  const inspectionStatus = currentInspection?.status ?? (workflowExecutionId && activityExecutionId && stage !== "expired" ? "loading" : "unavailable");
  const inspection = currentInspection?.inspection;
  const activityUrl = activityTestRunActivityUrl(view);
  const resolutionScope = workflowExecutionId && activityExecutionId ? { context, workflowExecutionId, activityExecutionId } : null;

  useEffect(() => {
    if (!workflowExecutionId || !activityExecutionId || stage === "expired") {
      setInspectionState({ identity: inspectionIdentity, status: "unavailable" });
      return;
    }

    const controller = new AbortController();
    let active = true;
    setInspectionState({ identity: inspectionIdentity, status: "loading" });
    getActivityExecutionInspection(context, workflowExecutionId, activityExecutionId, controller.signal).then(result => {
      if (!active) return;
      if (result.workflowExecutionId !== workflowExecutionId || result.activityExecutionId !== activityExecutionId) {
        setInspectionState({ identity: inspectionIdentity, status: "failed" });
      } else {
        setInspectionState({ identity: inspectionIdentity, status: "ready", inspection: result });
      }
    }, () => {
      if (active) setInspectionState({ identity: inspectionIdentity, status: "failed" });
    });

    return () => {
      active = false;
      controller.abort();
    };
  }, [activityExecutionId, context, inspectionIdentity, stage, workflowExecutionId]);

  const outputSnapshots = sourceVersion ? [] : latestSnapshotPerValue(inspection?.valueSnapshots.filter(snapshot => snapshot.subject === "ActivityOutput") ?? []);
  const inputSnapshots = latestSnapshotPerValue(inspection?.valueSnapshots.filter(snapshot => snapshot.subject === "ActivityInput") ?? []);
  const firstIncident = inspection?.incidents.find(incident => incident.message.trim());
  const outcomeNames = inspectionStatus === "ready" ? inspection?.outcomeNames ?? [] : [];
  const duration = formatDuration(inspection?.startedAt, inspection?.completedAt);

  return (
    <RuntimeValueEvidenceResolutionProvider scope={resolutionScope}>
      <section className={`ad-test-run-evidence is-${stage}`} aria-label="Test run result">
        <div className="ad-test-run-summary">
          <span className="ad-test-run-stage" role="status" aria-live="polite"><StatusChip tone={dispatchPhase === "cancelling" ? "warning" : stageTone(stage)}>{dispatchPhase === "cancelling" ? "Cancellation requested" : copy.label}</StatusChip></span>
          {resultStatus ? (
            <span className="ad-test-run-summary-fact" role="status" aria-label="Result status">
              <span>Result</span><strong>{resultStatus}</strong>
            </span>
          ) : null}
          {resultStatus === "Available" ? (
            <span className="ad-test-run-summary-fact" aria-label="Outcome"><span>Outcome</span><strong>{view.outcome}</strong></span>
          ) : !sourceVersion && !resultStatus && stage === "completed" ? (
            <span className="ad-test-run-summary-fact" aria-label="Outcome">
              <span>Outcome</span>
              <strong>{inspectionStatus === "loading" ? "Loading…"
                : inspectionStatus !== "ready" ? "Unavailable"
                  : outcomeNames.length ? outcomeNames.join(", ") : "None recorded"}</strong>
            </span>
          ) : null}
          {duration ? <span className="ad-test-run-summary-fact"><span>Duration</span><strong>{duration}</strong></span> : null}
          {stage !== "completed" && stage !== "faulted" && !view.failure && copy.description ? <p>{copy.description}</p> : null}
        </div>

        {stage === "faulted" ? (
          <div className="ad-inline-error ad-test-run-failure is-runtime" role="alert">
            <strong>Activity Definition failed</strong>
            <p>{view.failure?.message ?? firstIncident?.message ?? (inspectionStatus === "loading" ? "Loading failure details…" : "Failure details are unavailable. Expand Run details or open the full run data.")}</p>
          </div>
        ) : view.failure ? (
          <div className={`ad-inline-error ad-test-run-failure is-${view.failure.kind === "Validation" ? "validation" : "runtime"}`} role="alert">
            <strong>{view.failure.code === "activity.test-run.required-input" ? "Test Run not started" : view.failure.kind === "Validation" ? "Test Run preparation failed" : "Dispatch rejected"}</strong>
            <p>{view.failure.message}</p>
            {stage === "validation-rejected" ? <p>{view.failure.code === "activity.test-run.required-input"
              ? "No Runtime execution was started."
              : sourceVersion ? "No Runtime execution was started. Review the published version and its inputs."
                : "No Runtime execution was started. Review the draft, then try again."}</p> : null}
          </div>
        ) : null}
        {view.failure?.diagnostics.length ? (
          <ActivityDiagnosticList
            diagnostics={view.failure.diagnostics}
            label="Test Run rejection diagnostics"
            onFocus={async () => ({
              kind: "unsupported",
              announcement: "This Runtime diagnostic does not map to an editable draft control."
            })}
          />
        ) : null}

        {resultStatus === "Available" ? (
          <section className="ad-test-run-result" aria-labelledby={`${resultTitleId}-outputs`}>
            <h3 id={`${resultTitleId}-outputs`}>Committed outputs</h3>
            {committedOutputs.length === 0 ? <p className="ad-test-run-note">This execution produced no declared output values.</p>
              : <div className="wf-runtime-input-list ad-test-run-value-list" role="list" aria-label="Outputs">
                {committedOutputs.map(([key, value]) => {
                  const output = outputContract.find(member => member.referenceKey === key);
                  return <div key={key} role="listitem" className="wf-runtime-input ad-test-run-committed-output">
                    <header><strong>{output?.displayName?.trim() || output?.name || key}</strong></header>
                    <RuntimeCapturedValue value={value} />
                  </div>;
                })}
              </div>}
          </section>
        ) : resultDescription ? <p className="ad-test-run-note">{resultDescription}</p> : null}
        {!sourceVersion && !resultStatus && stage === "completed" ? (
          <section className="ad-test-run-result" aria-labelledby={`${resultTitleId}-outputs`}>
            <h3 id={`${resultTitleId}-outputs`}>Outputs</h3>
            {inspectionStatus === "loading" ? <p className="ad-test-run-note" role="status">Loading output evidence…</p>
              : inspectionStatus !== "ready" ? <p className="ad-test-run-note">Output evidence is unavailable.</p>
                : outputSnapshots.length === 0 ? <p className="ad-test-run-note">No output snapshots were recorded for this execution.</p>
                  : <div className="wf-runtime-input-list ad-test-run-value-list" role="list" aria-label="Outputs">
                    {outputSnapshots.map(snapshot => <RuntimeValueEvidenceCard
                      key={snapshot.evidenceId}
                      snapshot={snapshot}
                      showCaptureMode={false}
                    />)}
                  </div>}
          </section>
        ) : null}

        <details className="ad-test-run-details" onToggle={event => setDetailsOpen(event.currentTarget.open)}>
          <summary><ChevronRight size={14} aria-hidden className="ad-test-run-details-chevron" /> Run details</summary>
          {detailsOpen ? (
            <div className="ad-test-run-details-content">
              {stage !== "validation-rejected" && stage !== "dispatch-rejected" ? (
                <section className="ad-test-run-recorded-inputs" aria-labelledby={`${resultTitleId}-inputs`}>
                  <h3 id={`${resultTitleId}-inputs`}>Recorded inputs</h3>
                  {inspectionStatus === "loading" ? <p className="ad-test-run-note" role="status">Loading recorded inputs…</p>
                    : inspectionStatus !== "ready" ? <p className="ad-test-run-note">Recorded inputs are unavailable.</p>
                      : inputSnapshots.length === 0 ? <p className="ad-test-run-note">No input snapshots were recorded for this execution.</p>
                        : <div className="wf-runtime-input-list ad-test-run-value-list" role="list" aria-label="Recorded inputs">
                          {inputSnapshots.map(snapshot => <RuntimeValueEvidenceCard
                            key={snapshot.evidenceId}
                            snapshot={snapshot}
                            showCaptureMode={false}
                          />)}
                        </div>}
                </section>
              ) : null}
              <h3 className="ad-test-run-details-heading">Execution</h3>
              <dl className="ad-review-facts ad-test-run-technical">
                {sourceVersion ? <div><dt>Published version</dt><dd>{sourceVersion.version}</dd></div> : <div><dt>Draft revision</dt><dd>{view.draftRevision}</dd></div>}
                <div><dt>Requested</dt><dd>{formatTime(view.requestedAt)}</dd></div>
                <div><dt>Updated</dt><dd>{formatTime(view.updatedAt)}</dd></div>
                {inspection?.startedAt ? <div><dt>Started</dt><dd>{formatTime(inspection.startedAt)}</dd></div> : null}
                {inspection?.completedAt ? <div><dt>Completed</dt><dd>{formatTime(inspection.completedAt)}</dd></div> : null}
                <ActivityTestRunTechnicalIdentity label="Test Run" value={view.testRunId} copiedLabel="Test Run ID" onCopied={markCopied} onCopyFailed={markCopyFailed} />
                {workflowExecutionId ? <ActivityTestRunTechnicalIdentity label={activityExecutionId ? "Workflow execution" : "Reserved workflow execution"} value={workflowExecutionId} href={activityExecutionId ? activityTestRunWorkflowUrl(view) : null} onOpenRun={onOpenRun} copiedLabel="workflow execution ID" onCopied={markCopied} onCopyFailed={markCopyFailed} /> : null}
                {view.failure?.code ? <div><dt>Failure code</dt><dd><code>{safeCode(view.failure.code)}</code></dd></div> : null}
                {view.outerActivityExecutionId ? <ActivityTestRunTechnicalIdentity label="Outer activity execution" value={view.outerActivityExecutionId} href={activityTestRunActivityUrl(view)} onOpenRun={onOpenRun} copiedLabel="outer activity execution ID" onCopied={markCopied} onCopyFailed={markCopyFailed} /> : null}
                {view.artifactId ? <ActivityTestRunTechnicalIdentity label={sourceVersion ? "Executable" : "Wrapper executable"} value={view.artifactId} href={executableUrl} onOpenRun={onOpenRun} copiedLabel={sourceVersion ? "executable ID" : "wrapper artifact ID"} onCopied={markCopied} onCopyFailed={markCopyFailed} /> : null}
                {view.sourceReferenceId ? <ActivityTestRunTechnicalIdentity label="Source Reference" value={view.sourceReferenceId} href={executableUrl} onOpenRun={onOpenRun} copiedLabel="Source Reference ID" onCopied={markCopied} onCopyFailed={markCopyFailed} /> : null}
                {view.commandDispatchStatus ? <div><dt>Command dispatch</dt><dd>{view.commandDispatchStatus}</dd></div> : null}
              </dl>
              {copyStatus ? <p className="wf-copy-status" role="status" aria-live="polite">{copyStatus}</p> : null}
              {activityUrl ? <StudioButton className="ad-test-run-open-evidence" onClick={() => onOpenRun(activityUrl)}>
                <ExternalLink size={16} aria-hidden /> Open focused run data
              </StudioButton> : null}
              {view.sourceReferenceId ? <ExpirationEvidence view={view} /> : null}
              {history.length > 1 ? (
                <section className="ad-test-run-history-section" aria-label="Test Run rerun history">
                  <h3>Rerun history ({history.length})</h3>
                  <ol className="ad-test-run-history">
                    {history.map(item => <li key={item.testRunId}>
                      <code title={item.testRunId}>{shortenActivityTestRunIdentifier(item.testRunId)}</code>
                      <CopyValueButton scope={`activity-test-run-history:${item.testRunId}`} value={item.testRunId} ariaLabel="Copy historical Test Run ID" copiedLabel="historical Test Run ID" onCopied={markCopied} onCopyFailed={markCopyFailed} />
                      <span>{sourceVersion ? `version ${sourceVersion.version}` : `revision ${item.draftRevision}`} · {item.status}</span>
                    </li>)}
                  </ol>
                </section>
              ) : null}
            </div>
          ) : null}
        </details>
      </section>
    </RuntimeValueEvidenceResolutionProvider>
  );
}

function ActivityTestRunTechnicalIdentity({
  label,
  value,
  href,
  onOpenRun,
  copiedLabel,
  onCopied,
  onCopyFailed
}: {
  label: string;
  value: string;
  href?: string | null;
  onOpenRun?(path: string): void;
  copiedLabel: string;
  onCopied(label: string): void;
  onCopyFailed(label: string): void;
}) {
  const identity = <code title={value}>{shortenActivityTestRunIdentifier(value)}</code>;
  return (
    <div>
      <dt>{label}</dt>
      <dd className="ad-test-run-identity">
        {href && onOpenRun ? <StudioLink href={href} aria-label={`Open ${label}`} onClick={event => {
          if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
          event.preventDefault();
          onOpenRun(href);
        }}>{identity}</StudioLink> : identity}
        <CopyValueButton
          scope={`activity-test-run:${label}`}
          value={value}
          ariaLabel={`Copy ${copiedLabel}`}
          copiedLabel={copiedLabel}
          onCopied={onCopied}
          onCopyFailed={onCopyFailed}
        />
      </dd>
    </div>
  );
}

function ExpirationEvidence({ view }: { view: ActivityDraftTestRunView }) {
  useStudioTimeZone();
  const expiration = view.expiration;
  if (!expiration.sourceReferenceExpired) {
    return <p className="ad-test-run-expiry">Source Reference expires {formatTime(expiration.sourceReferenceExpiresAt)}. The durable receipt expires {formatTime(expiration.receiptExpiresAt)}.</p>;
  }
  if (expiration.runStillActive) {
    return <p className="ad-test-run-expiry"><strong>Run still active.</strong> The Source Reference lifetime elapsed, but Runtime continues this already-started execution and retains its run data.</p>;
  }
  if (expiration.evidenceRetained) {
    return <p className="ad-test-run-expiry"><strong>Source Reference expired.</strong> Run data is retained independently and remains available.</p>;
  }
  return <p className="ad-test-run-expiry"><strong>Test Run expired.</strong> Neither its Source Reference nor run data remains available.</p>;
}

const publishedResultDescriptions: Record<Exclude<PublishedActivityTestRunResultStatus, "Available">, string> = {
  Pending: "Waiting for a committed result.",
  Failed: "This Test Run ended without a successful result.",
  Unavailable: "The committed result could not be read.",
  Expired: "The committed result is no longer retained."
};

function publishedResultForVersion(view: ActivityDraftTestRunView, versionId: string): PublishedActivityTestRunResultStatus {
  // Published output and outcome travel together on the exact-version receipt, not the inspection API.
  return view.sourceVersionId === versionId ? committedResult(view) : "Unavailable";
}

function committedResult(view: ActivityDraftTestRunView): PublishedActivityTestRunResultStatus {
  switch (view.resultStatus) {
    case "Available": return view.outputs && typeof view.outcome === "string" ? "Available" : "Unavailable";
    case "Pending":
    case "Failed":
    case "Expired":
    case "Unavailable": return view.resultStatus;
    default: return "Unavailable";
  }
}

function stageCopy(stage: ActivityTestRunStage, published: boolean) {
  switch (stage) {
    case "accepted": return { label: "Dispatch accepted", description: "Waiting for scheduling details." };
    case "waiting": return { label: "Waiting for scheduling", description: "Waiting for the Activity Definition to start." };
    case "running": return { label: "Activity Definition is running", description: "Waiting for the result." };
    case "suspended": return { label: "Activity Definition is suspended", description: "Waiting for the Activity Definition to resume." };
    case "completed": return { label: "Completed", description: "" };
    case "faulted": return { label: "Activity Definition faulted", description: "" };
    case "cancelled": return { label: "Cancelled", description: "The Activity Definition was cancelled." };
    case "validation-rejected": return published
      ? { label: "Validation rejected", description: "The published activity failed validation before dispatch." }
      : { label: "Draft validation rejected", description: "The saved revision was rejected before dispatch." };
    case "dispatch-rejected": return { label: "Runtime rejected dispatch", description: "" };
    case "dispatch-ambiguous": return { label: "Reconciling", description: "Checking the dispatch receipt; no duplicate run will be started." };
    case "expired": return { label: "Test Run data expired", description: "" };
  }
}

function stageTone(stage: ActivityTestRunStage): StudioStatusTone {
  switch (stage) {
    case "completed": return "success";
    case "faulted":
    case "validation-rejected":
    case "dispatch-rejected": return "danger";
    case "cancelled":
    case "expired": return "warning";
    case "accepted":
    case "waiting":
    case "running":
    case "suspended":
    case "dispatch-ambiguous": return "accent";
  }
}

/** Runtime can record the same value more than once (for example per evaluation); show only the latest capture per value. */
function latestSnapshotPerValue(snapshots: ActivityExecutionInspectionValueSnapshot[]) {
  const latest = new Map<string, ActivityExecutionInspectionValueSnapshot>();
  for (const snapshot of snapshots) {
    const key = snapshot.inputKey?.trim() || snapshot.name;
    const current = latest.get(key);
    if (!current || (Date.parse(snapshot.capturedAt) || 0) >= (Date.parse(current.capturedAt) || 0)) latest.set(key, snapshot);
  }
  return [...latest.values()];
}

function formatDuration(startedAt?: string | null, completedAt?: string | null) {
  if (!startedAt || !completedAt) return null;
  const milliseconds = Date.parse(completedAt) - Date.parse(startedAt);
  if (!Number.isFinite(milliseconds) || milliseconds < 0) return null;
  if (milliseconds < 1000) return `${milliseconds} ms`;
  if (milliseconds < 60_000) return `${(milliseconds / 1000).toFixed(milliseconds < 10_000 ? 1 : 0)} s`;
  return `${Math.floor(milliseconds / 60_000)} min ${Math.round((milliseconds % 60_000) / 1000)} s`;
}

function preparationLabel(phase: PreparationPhase) {
  if (phase === "saving") return "Saving exact draft revision…";
  if (phase === "validating") return "Validating exact saved revision…";
  return "Test Run preparation failed";
}

function preparationDescription(phase: PreparationPhase) {
  if (phase === "saving") return "Studio is flushing autosave and will not dispatch an unsaved editor snapshot.";
  if (phase === "validating") return "The backend is validating the same revision that will be bound to the Test Run receipt.";
  return "The exact saved revision could not be confirmed. No Runtime dispatch was attempted.";
}

function dispatchRejectionDescription(status: number, published: boolean) {
  if (status === 401 || status === 403) {
    return "You are not authorized to dispatch this Test Run. No draft or Runtime identifiers were disclosed.";
  }
  if (status === 404) {
    return published
      ? "The selected published version is no longer available. No Runtime dispatch was accepted."
      : "The exact authorized draft is no longer available. No Runtime dispatch was accepted.";
  }
  if (status === 409) {
    return published
      ? "Runtime did not accept the Test Run for this version. Close the dialog and check the selected version before trying again."
      : "The exact draft revision changed before dispatch. Reopen Test Run to validate the latest saved revision.";
  }
  return "Runtime rejected the Test Run request before a durable receipt was accepted.";
}

function observationOutcome(stage: ActivityTestRunStage) {
  if (stage === "accepted") return "accepted";
  if (stage === "waiting") return "waiting";
  if (stage === "validation-rejected") return "validation-rejected";
  if (stage === "dispatch-rejected") return "dispatch-rejected";
  if (stage === "dispatch-ambiguous") return "reconciling";
  return stage;
}

function safeCode(code: string) {
  return /^[a-z0-9][a-z0-9._-]{0,127}$/.test(code) ? code : "activity.test-run.failure";
}

function formatTime(value: string) {
  const parsed = new Date(value);
  return Number.isNaN(parsed.valueOf()) ? "at the server-defined retention boundary" : formatStudioDate(parsed);
}

function clearError(
  setErrors: Dispatch<SetStateAction<Record<string, string>>>,
  key: string
) {
  setErrors(current => {
    if (!Object.prototype.hasOwnProperty.call(current, key)) return current;
    const next = { ...current };
    delete next[key];
    return next;
  });
}

function nextFrame() {
  return new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
}
