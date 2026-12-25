import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { Suspense, type ReactNode } from "react";
import { AlertCircle, Play } from "lucide-react";
import { CopyableIdentifier, StudioAlert, StudioButton, TechnicalDetails } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext, StudioTestStimulusEditorContribution } from "@elsa-workflows/studio-sdk";
import type { WorkflowExecutableSummary, WorkflowTestRunView } from "../workflow-model/workflowTypes";
import type { WorkflowTestRunState, WorkflowTestRunWaitDraftState } from "../editor/editorTypes";
import type { ValidationActivityLabels } from "../validation/validationActivityLabels";
import { formatDate } from "../shared/workflowFormatting";
import { isRejectedTestRun } from "../editor/editorHelpers";
import { WorkflowStatusBadge } from "../shared/WorkflowStatusBadge";
import { LazyWorkflowTestRunControls } from "./lazyTestDriveUi";
import type { TestRunObservation } from "./useTestRunObservation";
import { useTestRunExpired } from "../shared/useHasExpired";
import { StudioLink } from "../shared/StudioLink";

export function TestRunPanel({ testRun, context, currentDraftSignature, stimulusEditors, publishedEquivalent, onOpenRun, activityLabels, onRunViewUpdated, onWaitDraftUpdated, observation, executionControls, onRunAgain, children }: {
  testRun: WorkflowTestRunState | WorkflowTestRunView;
  context?: StudioEndpointContext;
  currentDraftSignature?: string;
  stimulusEditors?: StudioTestStimulusEditorContribution[];
  publishedEquivalent?: WorkflowExecutableSummary | null;
  onOpenRun(workflowExecutionId: string, initialTab?: "issues"): void;
  activityLabels?: ValidationActivityLabels;
  onRunViewUpdated?(view: WorkflowTestRunView): void;
  onWaitDraftUpdated?(waitId: string, draftState: WorkflowTestRunWaitDraftState): void;
  observation?: TestRunObservation;
  executionControls?: ReactNode;
  onRunAgain?(): void;
  /** What the run recorded, between its status and its technical details. */
  children?: ReactNode;
}) {
  useStudioTimeZone();
  // Past its expiry the Test Run's run page is no longer found, so Studio stops offering it.
  const expired = useTestRunExpired("view" in testRun ? testRun.view : testRun, observation?.status);

  const runState: WorkflowTestRunState = "view" in testRun
    ? testRun
    : { draftSignature: "", view: testRun, startLabel: "Direct start", workflowInputNames: [] };
  const view = runState.view;
  const stale = Boolean(currentDraftSignature && runState.draftSignature && runState.draftSignature !== currentDraftSignature);
  const actionEditor = runState.driverActionResult
    ? stimulusEditors?.find(editor => editor.id === runState.driverActionResult?.contributionId)
    : undefined;
  const ActionResult = actionEditor?.actionResultComponent;
  const rejected = isRejectedTestRun(view);
  const workflowExecutionId = view.workflowExecutionId;
  const triggerPrepared = view.status === "Prepared" && !workflowExecutionId;
  const execution = observation?.details?.instance;
  const canOpenRun = !observation || Boolean(execution);
  const activityCount = execution?.activityCount ?? view.activityCount;
  const incidentCount = execution?.incidentCount ?? view.incidentCount;
  const acceptedWithIncidents = !rejected && (hasAcceptedRuntimeIssue({ ...view, incidentCount }) || execution?.status === "Faulted");
  const summary = runtimeSummary(view, expired, observation, triggerPrepared, acceptedWithIncidents);
  // The equivalence signal resolves asynchronously; re-check the artifact id so a match computed for an
  // earlier test run never captions a newer one. A rejected dispatch can still mint a valid artifact id,
  // but pairing a green "identical" banner with a rejection reason reads as contradictory — suppress it.
  const equivalent = !stale && !rejected && publishedEquivalent && publishedEquivalent.artifactId === view.artifactId
    ? publishedEquivalent
    : null;

  const counts = [
    typeof activityCount === "number" ? formatEvidenceCount(activityCount, "activity") : null,
    typeof incidentCount === "number" ? formatEvidenceCount(incidentCount, "incident") : null
  ].filter(Boolean).join(" · ");

  return (
    <div className="wf-runtime-panel">
      <section className="wf-runtime-summary" aria-label="Test run summary" data-state={rejected ? "rejected" : acceptedWithIncidents ? "accepted-with-incidents" : "accepted"}>
        <div className="wf-runtime-status-outcome">
          <WorkflowStatusBadge status={summary.status} />
          <span className="wf-runtime-outcome" aria-live="polite">{summary.description}</span>
        </div>
        <div className="wf-runtime-actions">
          {workflowExecutionId && !expired ? <StudioButton disabled={!canOpenRun} onClick={() => onOpenRun(workflowExecutionId)}>Open run</StudioButton> : null}
          {onRunAgain ? <StudioButton onClick={onRunAgain}><Play size={14} aria-hidden="true" /> Run again</StudioButton> : null}
        </div>
        {stale ? <StudioAlert>The workflow has changed since this test run.</StudioAlert> : null}
        {executionControls}
        {runState.driverActionError ? <StudioAlert tone="danger">{runState.driverActionError}</StudioAlert> : null}
        {rejected && view.reason ? <RejectedReason reason={view.reason} activityLabels={activityLabels} /> : null}
        {acceptedWithIncidents ? (
          <div className="wf-runtime-incident-warning" role="status">
            <AlertCircle size={14} aria-hidden="true" />
            <span>{incidentCount != null && incidentCount > 0
              ? `The run recorded ${incidentCount} incident${incidentCount === 1 ? "" : "s"}.`
              : "The run has a runtime issue."}</span>
            {workflowExecutionId && !expired ? <StudioButton size="sm" disabled={!canOpenRun} onClick={() => onOpenRun(workflowExecutionId, "issues")}>Review incidents</StudioButton> : null}
          </div>
        ) : null}
        {ActionResult && runState.driverActionResult ? (
          <Suspense fallback={<p role="status">Loading Test Run response…</p>}>
            <ActionResult action={view.driverAction ?? { kind: runState.driverActionResult.value.kind }} result={runState.driverActionResult.value} />
          </Suspense>
        ) : null}
        {!rejected && context && onRunViewUpdated && "view" in testRun ? (
          <LazyWorkflowTestRunControls
            context={context}
            testRun={runState}
            stimulusEditors={stimulusEditors ?? []}
            onRunViewUpdated={onRunViewUpdated}
            onWaitDraftUpdated={onWaitDraftUpdated}
            observation={observation}
            showExecutionStatus={!execution}
            expired={expired}
          />
        ) : null}
      </section>

      {children}

      <TechnicalDetails key={view.testRunId}>
        <div className="wf-runtime-identifiers">
          <CopyableIdentifier label="Test run ID" value={view.testRunId} />
          {workflowExecutionId ? <CopyableIdentifier label="Run ID" value={workflowExecutionId} /> : null}
          {view.artifactId ? <CopyableIdentifier label="Executable ID" value={view.artifactId} /> : null}
        </div>
        <dl className="wf-runtime-meta">
          {counts ? <div><dt>Recorded</dt><dd>{counts}</dd></div> : null}
          <div><dt>Dispatch</dt><dd>{view.commandDispatchStatus ?? view.status}</dd></div>
          {execution?.subStatus ? <div><dt>Execution detail</dt><dd>{execution.subStatus}</dd></div> : null}
          <div><dt>Started by</dt><dd>{runState.startLabel ?? "Direct start"}</dd></div>
          {runState.workflowInputNames?.length ? <div><dt>Inputs</dt><dd>{runState.workflowInputNames.join(", ")}</dd></div> : null}
          <div><dt>Run data expires</dt><dd>{view.expiresAt ? formatDate(view.expiresAt) : "Not provided"}</dd></div>
          {view.artifactId ? <div><dt>Compiled as</dt><dd><StudioLink href={`/workflows/executables/${encodeURIComponent(view.artifactId)}`}>View executable</StudioLink></dd></div> : null}
        </dl>
        {equivalent ? <p className="wf-runtime-equivalence">Current draft has the same behavior as a published version.</p> : null}
      </TechnicalDetails>
    </div>
  );
}

function hasAcceptedRuntimeIssue(testRun: WorkflowTestRunView) {
  return testRun.commandDispatchStatus === "AcceptedButFaulted" || (typeof testRun.incidentCount === "number" && testRun.incidentCount > 0);
}

function formatEvidenceCount(count: number, label: string) {
  return `${count} ${count === 1 ? label : label === "activity" ? "activities" : `${label}s`}`;
}

function runtimeSummary(view: WorkflowTestRunView, expired: boolean, observation: TestRunObservation | undefined, prepared: boolean, runtimeIssue: boolean) {
  if (isRejectedTestRun(view)) return { status: "Rejected", description: "The server rejected this test run." };
  if (expired) return { status: "Expired", description: "This Test Run has expired. Start a new Test Run to test this draft." };
  const execution = observation?.details?.instance;
  const terminal = ["Completed", "Faulted", "Cancelled"].includes(execution?.status ?? "");
  if (!terminal && (view.status === "StopRequested" || view.status === "Stopped" && execution))
    return { status: "Stopping", description: "Stop requested. Waiting for runtime confirmation." };
  if (view.status === "Stopped" && !execution) return { status: "Stopped", description: "The test run was stopped." };
  if (execution) {
    const status = ["Completed", "Faulted", "Cancelled"].includes(execution.status) ? execution.status
      : observation?.waits.length || execution.status === "Suspended" ? "Waiting" : execution.status;
    const descriptions: Record<string, string> = {
      Completed: "Workflow execution completed.", Faulted: "Workflow execution needs attention.",
      Cancelled: "Workflow execution was cancelled.", Waiting: "Execution is waiting for input.",
      Running: "Workflow execution is running.", Pending: "Workflow execution is pending."
    };
    return { status, description: observation?.status === "paused"
      ? "Last confirmed, updates paused."
      : descriptions[status] ?? `Execution status: ${status}.` };
  }
  if (prepared) return { status: "Prepared", description: "Trigger prepared. Waiting for a test event." };
  if (runtimeIssue) return { status: "Needs attention", description: "The test was accepted with a runtime issue." };
  if (observation?.status === "disconnected" || observation?.status === "unavailable")
    return { status: "Unavailable", description: "Execution status is unavailable. Reconnect to refresh." };
  if (observation?.status === "paused") return { status: "Paused", description: "Execution observation is paused." };
  if (view.status === "DispatchDeferred") return { status: "Deferred", description: "Dispatch was deferred. Waiting for execution status." };
  if (view.status === "DispatchDuplicate") return { status: "Duplicate", description: "This start request was already dispatched. Waiting for execution status." };
  if (view.status === "DispatchAccepted") return { status: "Accepted", description: "Test accepted. Waiting for execution status." };
  return { status: view.status, description: `Test run status: ${view.status}.` };
}

function RejectedReason({
  reason,
  activityLabels
}: {
  reason: string;
  activityLabels?: ValidationActivityLabels;
}) {

  const humanized = activityLabels?.humanizeMessage(reason) ?? { message: reason };
  return (
    <div className="wf-runtime-reason" title={reason}>
      <AlertCircle size={14} />
      <span className="wf-runtime-reason-text">{humanized.message}</span>
      {humanized.code ? <span className="wf-alert-code">{humanized.code}</span> : null}
    </div>
  );
}
