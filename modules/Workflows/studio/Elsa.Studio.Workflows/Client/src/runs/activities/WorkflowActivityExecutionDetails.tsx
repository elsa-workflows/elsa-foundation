import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { getNotifications } from "../../shared/notifications";
import { workflowStateEffectLabels } from "../workflowInstanceInspection";
import { Component, lazy, Suspense, useEffect, useId, useMemo, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { Activity as ActivityIcon, ChevronRight, Info } from "lucide-react";
import { StudioButton, StudioTabPanel, StudioTabs, type StudioTabItem } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext, StudioExpressionEditorContribution, StudioExpressionSourceRendererContext } from "@elsa-workflows/studio-sdk";
import { getActivityExecutionInspection } from "../runtimeApi";
import type { ActivityCatalogItem, ActivityExecutionInspection, ActivityExecutionInspectionValueSnapshot, ActivityExecutionStateSummary } from "../../workflow-model/workflowTypes";
import type { ExecutableGraphNodeFacts } from "../../executables/executableGraph";
import { resolveRuntimeActivityLabel as resolveActivityLabel } from "./runtimeActivityDisplay";
import { readPortableExpressionDefinition } from "../../activity-properties/activityProperties";
import { isMaskedInput, readSecretReference } from "../../activity-properties/maskedInput";
import { buildInputInspectionRows, inputRuntimeSnapshot, readDeclaredActivityInputs, type InputInspectionRow, type InputInspectionState } from "./inputInspectionRows";
import { formatActivityVersion, formatDate, formatDuration, shortTypeName } from "../../shared/workflowFormatting";
import { CopyValueButton } from "../../executables/executableShared";
import { WorkflowStatusBadge } from "../../shared/WorkflowStatusBadge";
import { formatCaptureMode, formatCapturedPayload, runtimeValueContextId, RuntimeValueEvidenceCard, RuntimeValueEvidenceContent, RuntimeValueEvidenceResolutionProvider } from "./RuntimeValueEvidence";
import "./activityInspection.css";
import type { PreparedAttachedExecution } from "../../test-runs/prepareAttachedExecution";
import { ExecutionWarningBadge, ExecutionWarningsSection } from "../ExecutionWarnings";

const ActivityHistoryJournal = lazy(async () => ({ default: (await import("../history/HistoryInspection")).ActivityHistoryJournal }));

const valueRecordingHint = "A published workflow records step values only when its author turns that on, under Recorded values in the workflow's properties.";

export type ActivityExecutionDetailView = "overview" | "inputs" | "outputs" | "events";
export type ActivityExecutionInitialView = ActivityExecutionDetailView | "journal" | "data";

function normalizeInitialView(view: ActivityExecutionInitialView): ActivityExecutionDetailView {
  if (view === "journal") return "events";
  if (view === "data") return "overview";
  return view;
}

type ActivityExecutionInspectionState = {
  activityExecutionId: string | null;
  workflowExecutionId: string | null;
  contextIdentity: number | string | null;
  status: "idle" | "loading" | "ready" | "failed";
  inspection: ActivityExecutionInspection | null;
  error: string;
};

function resolveReportedCount(count: number | null | undefined, legacyIds: readonly unknown[] | null | undefined) {
  return count !== undefined ? count : Array.isArray(legacyIds) ? legacyIds.length : null;
}

export function WorkflowActivityExecutionDetails({
  executionNavigation,
  childExecutions,
  context,
  activity,
  activityCatalog,
  executableNodeFacts,
  expressionEditors = [],
  focusInputKey = null,
  onSelectEvidence,
  refreshKey = 0,
  compact = false,
  prepared,
  initialView = "overview",
  historyRefreshKey,
  onFocusHistory
}: {
  prepared?: PreparedAttachedExecution;
  initialView?: ActivityExecutionInitialView;
  historyRefreshKey?: string | number;
  onFocusHistory?(activityExecutionId: string): void;
  /** Beside a canvas that names the activity already: only what it recorded, its values first. */
  compact?: boolean;
  refreshKey?: number;
  executionNavigation?: ReactNode;
  childExecutions?: ReactNode;
  context: StudioEndpointContext;
  activity: ActivityExecutionStateSummary | null;
  activityCatalog: ActivityCatalogItem[];
  executableNodeFacts?: ExecutableGraphNodeFacts;
  expressionEditors?: StudioExpressionEditorContribution[];
  focusInputKey?: string | null;
  onSelectEvidence?(evidenceId: string): void;
}) {
  useStudioTimeZone();
  const selectedActivityExecutionId = activity?.activityExecutionId ?? null;
  const selectedWorkflowExecutionId = activity?.workflowExecutionId ?? null;
  const selectedContextIdentity = runtimeValueContextId(context);
  const copyScope = `${selectedContextIdentity}:${selectedWorkflowExecutionId ?? ""}:${selectedActivityExecutionId ?? ""}`;
  const preparedInspection = prepared?.contextIdentity === selectedContextIdentity && prepared?.inspection?.workflowExecutionId === selectedWorkflowExecutionId
    && prepared.inspection.activityExecutionId === selectedActivityExecutionId ? prepared.inspection : null;
  const [inspectionState, setInspectionState] = useState<ActivityExecutionInspectionState>({
    activityExecutionId: null,
    workflowExecutionId: null,
    contextIdentity: null,
    status: "idle",
    inspection: null,
    error: ""
  });
  const [copyStatus, setCopyStatus] = useState("");
  const journalRefreshKey = historyRefreshKey ?? JSON.stringify([activity?.status, activity?.completedAt]);
  const historyIdentity = JSON.stringify([selectedContextIdentity, selectedWorkflowExecutionId, selectedActivityExecutionId]);
  const normalizedInitialView = normalizeInitialView(initialView);
  const [activeDetailTab, setActiveDetailTab] = useState<ActivityExecutionDetailView>(() => focusInputKey ? "inputs" : normalizedInitialView);
  const detailTabsId = useId();
  const [eventsOpen, setEventsOpen] = useState(false);

  useEffect(() => {
    if (focusInputKey) setActiveDetailTab("inputs");
  }, [focusInputKey, historyIdentity]);

  const requestedRevision = useRef(refreshKey); requestedRevision.current = refreshKey;
  const refreshInspection = useRef<(() => void) | null>(null);
  useEffect(() => {
    setCopyStatus("");
    if (!selectedActivityExecutionId || !selectedWorkflowExecutionId) {
      setInspectionState({ activityExecutionId: null, workflowExecutionId: null, contextIdentity: selectedContextIdentity, status: "idle", inspection: null, error: "" });
      return;
    }

    const controller = new AbortController();
    const activityExecutionId = selectedActivityExecutionId;
    const workflowExecutionId = selectedWorkflowExecutionId;
    let running = false;
    let confirmed: number | null = preparedInspection ? requestedRevision.current : null;
    if (preparedInspection) setInspectionState({ activityExecutionId, workflowExecutionId, contextIdentity: selectedContextIdentity, status: "ready", inspection: preparedInspection, error: "" });
    const load = async () => {
      if (running || controller.signal.aborted || confirmed === requestedRevision.current) return;
      running = true;
      try {
        do {
          const revision = requestedRevision.current;
          setInspectionState(previous => previous.status === "ready" && previous.activityExecutionId === activityExecutionId
            && previous.workflowExecutionId === workflowExecutionId && previous.contextIdentity === selectedContextIdentity ? previous
            : { activityExecutionId, workflowExecutionId, contextIdentity: selectedContextIdentity, status: "loading", inspection: null, error: "" });
          try {
            const inspection = await getActivityExecutionInspection(context, workflowExecutionId, activityExecutionId, controller.signal);
            if (controller.signal.aborted) return;
            if (inspection.workflowExecutionId !== workflowExecutionId || inspection.activityExecutionId !== activityExecutionId) {
              setInspectionState({ activityExecutionId, workflowExecutionId, contextIdentity: selectedContextIdentity,
                status: "failed", inspection: null, error: "Run identity did not match the selected occurrence." });
            } else setInspectionState({ activityExecutionId, workflowExecutionId, contextIdentity: selectedContextIdentity, status: "ready", inspection, error: "" });
          } catch (error) {
            if (controller.signal.aborted) return;
            setInspectionState({ activityExecutionId, workflowExecutionId, contextIdentity: selectedContextIdentity,
              status: "failed", inspection: null, error: error instanceof Error ? error.message : String(error) });
          }
          confirmed = revision;
        } while (confirmed !== requestedRevision.current);
      } finally { running = false; }
    };
    const start = () => { void load(); }; refreshInspection.current = start; start();
    return () => { controller.abort(); if (refreshInspection.current === start) refreshInspection.current = null; };
  }, [context, preparedInspection, selectedActivityExecutionId, selectedContextIdentity, selectedWorkflowExecutionId]);
  // Live revisions coalesce behind the current exact read; identity changes still cancel it immediately.
  useEffect(() => { refreshInspection.current?.(); }, [refreshKey]);

  const currentInspectionState: ActivityExecutionInspectionState =
    inspectionState.activityExecutionId === selectedActivityExecutionId &&
    inspectionState.workflowExecutionId === selectedWorkflowExecutionId &&
    inspectionState.contextIdentity === selectedContextIdentity
      ? inspectionState
      : preparedInspection ? { activityExecutionId: selectedActivityExecutionId, workflowExecutionId: selectedWorkflowExecutionId, contextIdentity: selectedContextIdentity, status: "ready", inspection: preparedInspection, error: "" }
      : selectedActivityExecutionId && selectedWorkflowExecutionId
        ? { activityExecutionId: selectedActivityExecutionId, workflowExecutionId: selectedWorkflowExecutionId, contextIdentity: selectedContextIdentity, status: "loading", inspection: null, error: "" }
        : { activityExecutionId: null, workflowExecutionId: null, contextIdentity: selectedContextIdentity, status: "idle", inspection: null, error: "" };
  const resolutionScope = useMemo(
    () => selectedActivityExecutionId && selectedWorkflowExecutionId
      ? { context, activityExecutionId: selectedActivityExecutionId, workflowExecutionId: selectedWorkflowExecutionId, preparedValues: preparedInspection ? prepared?.values : undefined }
      : null,
    [context, prepared, preparedInspection, selectedActivityExecutionId, selectedWorkflowExecutionId]);

  if (!activity) {
    return (
      <section className="wf-instance-section">
        <h4>Activity</h4>
        <p>No activity selected.</p>
      </section>
    );
  }

  const catalogItem = activityCatalog.find(item => item.activityTypeKey === activity.activityType);
  const declaredInputs = readDeclaredActivityInputs(catalogItem?.inputs);
  const inputEvaluations = currentInspectionState.status === "ready"
    ? (currentInspectionState.inspection?.valueSnapshots ?? []).filter(snapshot => snapshot.subject === "ActivityInput")
    : [];
  const inputRows = buildInputInspectionRows({
    declarations: declaredInputs,
    authoredSources: executableNodeFacts?.authoredInputs ?? [],
    compiledBindings: executableNodeFacts?.inputBindings ?? [],
    evaluations: inputEvaluations,
    authoredSourceAccess: executableNodeFacts?.authoredInputsAccess
  });
  const outputCount = currentInspectionState.status === "ready"
    ? (currentInspectionState.inspection?.valueSnapshots ?? []).filter(snapshot => snapshot.subject === "ActivityOutput").length
    : 0;
  const incidentDetails = currentInspectionState.inspection?.incidents;
  const recordedIncidents = Array.isArray(incidentDetails) ? incidentDetails : null;
  const activityLabel = resolveActivityLabel(
    executableNodeFacts?.presentation,
    catalogItem,
    activity.activityType);
  const activityDescription = executableNodeFacts?.presentation?.description?.trim();
  const activityTypeLabel = shortTypeName(activity.activityType) ?? activity.activityType;
  const overviewVersion = formatActivityVersion(activity.activityTypeVersion);
  // The refreshed record, because the activity can have ended since it was chosen.
  const recorded = currentInspectionState.inspection ?? activity;
  const startedLabel = formatDate(recorded.startedAt);
  const completedLabel = formatDate(recorded.completedAt);
  const durationLabel = formatDuration(recorded.startedAt, recorded.completedAt) || "Unknown";
  const incidentCount = resolveReportedCount(activity.incidentCount, activity.incidentIds);
  const detailTabs: StudioTabItem[] = [
    { id: "overview", label: "Overview" },
    { id: "inputs", label: "Inputs", count: inputRows.length || undefined },
    { id: "outputs", label: "Outputs", count: outputCount || undefined },
    { id: "events", label: "Events" }
  ];
  const panelFor = (tab: ActivityExecutionDetailView) => ({ baseId: detailTabsId, index: detailTabs.findIndex(item => item.id === tab), hidden: activeDetailTab !== tab });
  const executionDetailRows = [
    ...(compact ? [
      { label: "Status", value: recorded.status, copiedLabel: "activity status" },
      { label: "Outcome", value: currentInspectionState.inspection ? currentInspectionState.inspection.outcomeNames?.join(", ") || "None recorded" : "Unavailable", copiedLabel: "outcome" },
      { label: "Started", value: startedLabel, copiedLabel: "start time" },
      { label: "Elapsed", value: durationLabel, copiedLabel: "duration" },
      { label: "Incidents", value: incidentCount == null ? "Unavailable" : String(incidentCount), copiedLabel: "incident count" }
    ] : []),
    { label: "Activity Execution ID", value: activity.activityExecutionId, copiedLabel: "activity execution ID", code: true },
    { label: "Authored Activity ID", value: activity.authoredActivityId, copiedLabel: "authored activity ID", code: true },
    { label: "Activity type", value: `${activity.activityType}@${activity.activityTypeVersion}`, copiedLabel: "activity type", code: true },
    { label: "Completed", value: completedLabel, copiedLabel: "completion time" }
  ];
  const markCopied = (label: string) => { setCopyStatus(""); getNotifications().notify({ level: "success", title: `Copied ${label}.` }); };
  const markCopyFailed = (label: string) => setCopyStatus(`Could not copy ${label}.`);

  const incidents = currentInspectionState.status === "ready" && (recordedIncidents === null || recordedIncidents.length > 0) ? <section className="wf-instance-section wf-activity-incidents" aria-label="Activity incidents">
    <header className="wf-runtime-evidence-heading">
      <h4>{compact ? "Why it failed" : "Incidents"}</h4>
      {recordedIncidents && !compact ? <span className="wf-runtime-evidence-count" aria-label={`${recordedIncidents.length} incidents`}>{recordedIncidents.length}</span> : null}
    </header>
    {recordedIncidents === null ? <p>Incident details are unavailable for this execution.</p> : <ul>{recordedIncidents.map(incident => <li key={incident.incidentId}>
      {compact ? null : <WorkflowStatusBadge status={incident.status} />}<p>{incident.message}</p><small>{incident.failureType}</small>
    </li>)}</ul>}
  </section> : null;

  const executionDetails = <details className="wf-activity-inspection-disclosure wf-activity-execution-details">
    <summary>
      <ChevronRight size={14} aria-hidden="true" />
      <span>Execution details</span>
      <small>{executionDetailRows.length} values</small>
    </summary>
    <dl className="wf-activity-detail-list">
      {executionDetailRows.map(row => (
        <ActivityMetadataValue scope={copyScope} key={row.label} {...row} onCopied={markCopied} onCopyFailed={markCopyFailed} />
      ))}
    </dl>
  </details>;
  const recordingHint = compact ? undefined : valueRecordingHint;
  const inputs = <WorkflowActivityInputEvidence
    state={currentInspectionState}
    rows={inputRows}
    executableNodeFacts={executableNodeFacts}
    expressionEditors={expressionEditors}
    focusInputKey={focusInputKey}
    recordingHint={recordingHint}
  />;
  const outputs = <WorkflowActivityValueEvidence
    state={currentInspectionState}
    subject="ActivityOutput"
    title="Outputs"
    loadingText="Loading recorded outputs..."
    failureText="Recorded outputs are unavailable."
    emptyText="No outputs recorded."
    recordingHint={recordingHint}
  />;
  const events = <Suspense fallback={<p className="wf-instance-note" role="status">Loading activity events…</p>}>
    <ActivityHistoryJournal
      key={historyIdentity}
      context={context}
      workflowExecutionId={activity.workflowExecutionId}
      activityExecutionId={activity.activityExecutionId}
      refreshKey={journalRefreshKey}
      onOpenTimeline={onFocusHistory}
      onActivity={onSelectEvidence}
    />
  </Suspense>;

  return (
    <>
      {compact ? null : <section className="wf-instance-section wf-activity-overview">
        <div className="wf-activity-overview-heading">
          <span className="wf-activity-overview-icon" aria-hidden="true">
            <ActivityIcon size={18} />
          </span>
          <div className="wf-activity-overview-title">
            <span className="wf-activity-overview-eyebrow">Selected activity</span>
            <div className="wf-activity-copy-line">
              <h4 title={activityLabel}>{activityLabel}</h4>
              {currentInspectionState.status === "ready" ? <ExecutionWarningBadge warnings={currentInspectionState.inspection?.warnings} /> : null}
              <CopyValueButton
                scope={copyScope}
                value={activityLabel}
                ariaLabel="Copy activity name"
                copiedLabel="activity name"
                onCopied={markCopied}
                onCopyFailed={markCopyFailed}
              />
            </div>
            {activityDescription
              ? <p className="wf-activity-overview-description">{activityDescription}</p>
              : null}
            <div className="wf-activity-copy-line wf-activity-overview-type">
              <span title={activity.activityType}>{activityTypeLabel} <small title={overviewVersion.full}>v{overviewVersion.short}</small></span>
            </div>
          </div>
          <span className="wf-activity-overview-status">
            <WorkflowStatusBadge status={activity.status} />
            <CopyValueButton
              scope={copyScope}
              value={activity.status}
              ariaLabel="Copy activity status"
              copiedLabel="activity status"
              onCopied={markCopied}
              onCopyFailed={markCopyFailed}
            />
          </span>
        </div>
      </section>}
      {copyStatus ? <p className="wf-copy-status" role="status" aria-live="polite">{copyStatus}</p> : null}
      {executionNavigation}
      {childExecutions}
      <RuntimeValueEvidenceResolutionProvider scope={resolutionScope}>
        {currentInspectionState.status === "ready" && workflowStateEffectLabels(currentInspectionState.inspection?.workflowStateEffects).length > 0 ? (
          <section className="wf-instance-section" aria-label="Committed workflow changes">
            <h4>Committed workflow changes</h4>
            <p>{workflowStateEffectLabels(currentInspectionState.inspection?.workflowStateEffects).join(", ")}</p>
            <small>Later failed or cancelled work adds no committed changes.</small>
            <ul>{currentInspectionState.inspection?.workflowStateEffectReceipts?.map((receipt, index) => (
              <li key={index}>{receipt.transition === "Suspension" ? "Suspension" : "Completion"} accepted <time dateTime={receipt.acceptedAt}>{formatDate(receipt.acceptedAt)}</time>: {workflowStateEffectLabels(receipt.kinds).join(", ")}{receipt.attemptId ? <small> · Attempt {receipt.attemptId}</small> : null}</li>
            ))}</ul>
          </section>
        ) : null}
        {currentInspectionState.status === "ready" ? <ExecutionWarningsSection warnings={currentInspectionState.inspection?.warnings} /> : null}
        {compact ? incidents : null}
        {compact ? <div className="wf-activity-inspection-sections">
          {inputs}
          {outputs}
          {executionDetails}
          <details className="wf-activity-inspection-disclosure" onToggle={event => setEventsOpen(event.currentTarget.open)}>
            <summary><ChevronRight size={14} aria-hidden="true" /><span>Events</span></summary>
            {eventsOpen ? events : null}
          </details>
        </div> : <>
          <StudioTabs
            baseId={detailTabsId}
            tabs={detailTabs}
            activeTab={activeDetailTab}
            onSelect={tab => setActiveDetailTab(tab as ActivityExecutionDetailView)}
            ariaLabel="Activity execution details"
            className="wf-activity-inspection-tabs"
            compact
          />
          <StudioTabPanel {...panelFor("overview")} className="wf-activity-inspection-tab-panel">
            <dl className="wf-activity-summary-grid">
              <ActivityMetadataValue scope={copyScope} label="Started" value={startedLabel} copiedLabel="start time" onCopied={markCopied} onCopyFailed={markCopyFailed} />
              <ActivityMetadataValue scope={copyScope} label="Duration" value={durationLabel} copiedLabel="duration" onCopied={markCopied} onCopyFailed={markCopyFailed} />
              <ActivityMetadataValue scope={copyScope} label="Incidents" value={incidentCount == null ? "Unavailable" : String(incidentCount)} copiedLabel="incident count" onCopied={markCopied} onCopyFailed={markCopyFailed} />
            </dl>
            {incidents}
            <WorkflowActivityOutcomeEvidence state={currentInspectionState} />
            <section className="wf-instance-section">{executionDetails}</section>
          </StudioTabPanel>
          <StudioTabPanel {...panelFor("inputs")} className="wf-activity-inspection-tab-panel">
            {activeDetailTab !== "events" ? inputs : null}
          </StudioTabPanel>
          <StudioTabPanel {...panelFor("outputs")} className="wf-activity-inspection-tab-panel">
            {activeDetailTab !== "events" ? outputs : null}
          </StudioTabPanel>
          <StudioTabPanel {...panelFor("events")} className="wf-activity-inspection-tab-panel wf-activity-inspection-tab-panel--flush">
            {activeDetailTab === "events" ? events : null}
          </StudioTabPanel>
        </>}
      </RuntimeValueEvidenceResolutionProvider>
    </>
  );
}

function WorkflowActivityOutcomeEvidence({ state }: { state: ActivityExecutionInspectionState }) {

  if (state.status === "idle") return null;
  const outcomeNames = state.status === "ready" ? state.inspection?.outcomeNames ?? [] : [];
  const presentation = state.status === "ready"
    ? outcomeNames.length > 0 ? "recorded" : "empty"
    : state.status === "loading" ? "loading" : "unavailable";

  return (
    <section className="wf-instance-section wf-activity-outcomes" data-state={presentation}>
      <h4 className="wf-activity-outcomes-heading">Outcomes</h4>
      {state.status === "loading" ? <p className="wf-activity-outcome-status">Loading runtime outcomes...</p>
        : state.status === "failed" ? <>
          <p className="wf-activity-outcome-status">Runtime outcomes are unavailable.</p>
          {state.error ? <p className="wf-instance-note wf-activity-outcome-error">{state.error}</p> : null}
        </>
          : outcomeNames.length === 0 ? <p className="wf-activity-outcome-status">No runtime outcomes were recorded for this execution.</p>
            : <div className="wf-activity-outcome-list" role="list">
              {outcomeNames.map((outcomeName, index) => (
                <span className="wf-activity-outcome-chip" role="listitem" key={`${outcomeName}:${index}`}>{outcomeName}</span>
              ))}
            </div>}
    </section>
  );
}

function ActivityMetadataValue({
  scope,
  label,
  value,
  copiedLabel,
  code = false,
  onCopied,
  onCopyFailed
}: {
  scope?: object | string;
  label: string;
  value: string;
  copiedLabel: string;
  code?: boolean;
  onCopied(label: string): void;
  onCopyFailed(label: string): void;
}) {

  const content = code ? <code title={value}>{value}</code> : <span title={value}>{value}</span>;

  return (
    <div className="wf-activity-meta-item">
      <dt>{label}</dt>
      <dd>
        <span className="wf-activity-meta-value">{content}</span>
        <CopyValueButton
          scope={scope}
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

function WorkflowActivityInputEvidence({
  state,
  rows,
  executableNodeFacts,
  expressionEditors,
  focusInputKey,
  recordingHint
}: {
  state: ActivityExecutionInspectionState;
  rows: InputInspectionRow[];
  executableNodeFacts?: ExecutableGraphNodeFacts;
  expressionEditors: StudioExpressionEditorContribution[];
  focusInputKey: string | null;
  recordingHint?: string;
}) {

  if (state.status === "idle") return null;

  return (
    <section className="wf-instance-section">
      <header className="wf-runtime-evidence-heading">
        <h4>
          Inputs
          {rows.length > 0 ? <span className="wf-runtime-evidence-count" aria-label={`${rows.length} inputs`}>{rows.length}</span> : null}
        </h4>
        <span className="wf-input-inspection-caption">Runtime values</span>
      </header>
      {state.status === "loading" ? <p>Loading recorded inputs...</p> : null}
      {state.status === "failed" ? (
        <>
          <p>Recorded inputs are unavailable. Authored source remains independently inspectable where permitted.</p>
          {state.error ? <p className="wf-instance-note">{state.error}</p> : null}
        </>
      ) : null}
      {rows.length === 0 && state.status === "ready" ? <p>No inputs.</p> : null}
      {rows.length > 0 && state.status === "ready" && !rows.some(inputRuntimeSnapshot)
        ? <p className="wf-instance-note">No inputs recorded. {recordingHint}</p> : null}
      {rows.length > 0 ? (
        <div className="wf-runtime-input-list wf-input-inspection-list" role="list">
          {rows.map(row => (
            <InputInspectionRowCard
              key={row.rowKey}
              row={row}
              sourceAccess={executableNodeFacts?.authoredInputsAccess}
              expressionEditors={expressionEditors}
              focusInput={!!focusInputKey && row.inputKey === focusInputKey}
              inspectionStatus={state.status}
            />
          ))}
        </div>
      ) : null}
    </section>
  );
}

function sourceValueFallback(_row: InputInspectionRow, source: InputInspectionRow["authoredSource"], sourceProtected: boolean) {
  if (sourceProtected || !source || !source.expressionType) return false;
  const portableDefinition = readPortableExpressionDefinition(source.value, source.expressionType);
  return portableDefinition?.source ?? source.value;
}

function AuthoredSourceValueFallback({ source }: { source: InputInspectionRow["authoredSource"] }) {
  const expressionType = source?.expressionType || "Unknown";
  const portableDefinition = source ? readPortableExpressionDefinition(source.value, expressionType) : null;
  const sourceValue = portableDefinition?.source ?? source?.value;
  const text = formatCapturedPayload(sourceValue);
  const bounded = text.length > 4_000 ? `${text.slice(0, 3_997)}...` : text;

  return (
    <div className="wf-input-inspection-authored-fallback">
      <small>Authored value</small>
      {bounded.includes("\n") || bounded.length > 160 ? <pre>{bounded}</pre> : <code>{bounded}</code>}
    </div>
  );
}

function InputInspectionRowCard({
  row,
  sourceAccess,
  expressionEditors,
  focusInput = false,
  inspectionStatus
}: {
  row: InputInspectionRow;
  sourceAccess?: string | null;
  expressionEditors: StudioExpressionEditorContribution[];
  focusInput?: boolean;
  inspectionStatus: ActivityExecutionInspectionState["status"];
}) {
  useStudioTimeZone();
  const latest = row.latestEvaluation;
  // The input's declaration counts as much as the per-record flags: a masked input (a password hint, or declared
  // sensitive or secret-only) shows nothing of its authored source but the name of a Secret Reference it is bound
  // to, even when the backend did not flag the record. Any other source stays hidden, and so does a masked input's
  // compiled binding, whose fields Studio cannot vet. A record the backend flagged stays hidden.
  const masked = !!row.declaration && isMaskedInput(row.declaration);
  const secretReference = masked ? readSecretReference(row.authoredSource?.expressionType, row.authoredSource?.value) : null;
  const shownSource = secretReference && row.authoredSource ? { ...row.authoredSource, value: secretReference.name } : row.authoredSource;
  const sourceProtected = isProtectedSourceAccess(sourceAccess) || isProtectedSourceAccess(row.authoredSource?.accessState ?? row.authoredSource?.access) || !!row.authoredSource?.isSensitive || !!row.compiledBinding?.isSensitive || !!latest?.isSensitive
    || (masked && !secretReference);
  const regionId = useId();
  const rowRef = useRef<HTMLDivElement>(null);
  const [detailsOpen, setDetailsOpen] = useState(false);

  const focusDetailsButton = () => rowRef.current?.querySelector<HTMLButtonElement>(".wf-input-inspection-info")?.focus();
  const closeDetailsOnEscape = (event: KeyboardEvent<HTMLElement>) => {
    if (event.key !== "Escape" || event.defaultPrevented || !detailsOpen) return;
    event.preventDefault();
    event.stopPropagation();
    setDetailsOpen(false);
    focusDetailsButton();
  };

  useEffect(() => {
    if (!focusInput) return;
    setDetailsOpen(true);
    const frame = requestAnimationFrame(() => {
      const button = rowRef.current?.querySelector<HTMLButtonElement>(".wf-input-inspection-info");
      button?.focus();
      button?.scrollIntoView?.({ block: "nearest" });
    });
    return () => cancelAnimationFrame(frame);
  }, [focusInput, row.rowKey]);

  const runtimeSnapshot = inputRuntimeSnapshot(row);

  return (
    <div ref={rowRef} className="wf-runtime-input wf-input-inspection-row" role="listitem">
      <div className="wf-input-inspection-value-row">
        <div className="wf-input-inspection-identity">
          <strong className="wf-input-inspection-name">{row.name}</strong>
        </div>
        <div className="wf-input-inspection-value" aria-label={`${row.name} runtime value`}>
          {runtimeSnapshot ? <RuntimeValueEvidenceContent snapshot={runtimeSnapshot} presentation="input" /> : (
            inspectionStatus === "loading" ? <p className="wf-input-inspection-unavailable">Loading captured value…</p>
              : inspectionStatus === "failed" ? <p className="wf-input-inspection-unavailable">Run data unavailable</p>
              : sourceValueFallback(row, shownSource, sourceProtected)
                ? <AuthoredSourceValueFallback source={shownSource} />
                : <p className="wf-input-inspection-unavailable">No evaluation data recorded</p>
          )}
        </div>
        <StudioButton
          variant="ghost"
          size="sm"
          className="wf-input-inspection-info"
          aria-label={`Technical details for ${row.name}`}
          title={`Technical details for ${row.name}`}
          aria-expanded={detailsOpen}
          aria-controls={regionId}
          onClick={() => setDetailsOpen(open => !open)}
          onKeyDown={closeDetailsOnEscape}
        >
          <Info size={16} aria-hidden="true" />
        </StudioButton>
      </div>
      <div
        id={regionId}
        role="region"
        aria-label={`${row.name} technical details`}
        className="wf-input-inspection-content"
        hidden={!detailsOpen}
        onKeyDown={closeDetailsOnEscape}
      >
        <section className="wf-input-inspection-detail wf-input-inspection-source" aria-label={`${row.name} authored source`}>
          <h5>Authored source</h5>
          <AuthoredInputSource
            row={row}
            source={shownSource}
            compiledBindingShown={!masked}
            sourceAccess={sourceAccess}
            protectedSource={sourceProtected}
            expressionEditors={expressionEditors}
          />
        </section>
        <section className="wf-input-inspection-detail" aria-label={`${row.name} run data`}>
          <h5>Capture details</h5>
          <dl className="wf-input-inspection-metadata">
            {[
              ["Type", row.declaredType || "Unknown type"],
              ...(latest ? [
                ["Capture", formatCaptureMode(latest.captureMode)],
                ["Captured", formatDate(latest.capturedAt)]
              ] : [])
            ].map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}
          </dl>
          {!latest ? <p>No runtime evaluation was recorded.</p> : null}
          {row.states.length > 0 ? <p className="wf-instance-note">{row.states.map(formatInputInspectionState).join(" · ")}</p> : null}
          {row.evaluations.length > 1 ? <InputEvaluationHistory evaluations={row.evaluations} /> : null}
        </section>
      </div>
    </div>
  );
}

function InputEvaluationHistory({ evaluations }: { evaluations: ActivityExecutionInspectionValueSnapshot[] }) {
  useStudioTimeZone();
  return (
    <details>
      <summary>Evaluation history ({evaluations.length})</summary>
      <ol>
        {evaluations.map(evaluation => (
          <li key={evaluation.evidenceId}>{formatDate(evaluation.capturedAt)}</li>
        ))}
      </ol>
    </details>
  );
}

function AuthoredInputSource({
  row,
  source,
  compiledBindingShown,
  sourceAccess,
  protectedSource,
  expressionEditors
}: {
  row: InputInspectionRow;
  source: InputInspectionRow["authoredSource"];
  compiledBindingShown: boolean;
  sourceAccess?: string | null;
  protectedSource: boolean;
  expressionEditors: StudioExpressionEditorContribution[];
}) {

  if (protectedSource) {
    return <p>{isProtectedSourceAccess(sourceAccess) ? "Authored source is hidden by source permissions." : "Authored source is protected because this input is sensitive."}</p>;
  }

  const expressionType = source?.expressionType || "Unknown";
  const portableDefinition = source
    ? readPortableExpressionDefinition(source.value, expressionType)
    : null;
  const sourceValue = portableDefinition?.source ?? source?.value;
  const fallback = source ? <GenericExpressionSource expressionType={expressionType} value={sourceValue} expanded /> : null;
  const renderer = source ? resolveExpressionSourceRenderer(expressionEditors, row, expressionType) : undefined;
  const Renderer = renderer?.sourceRenderer?.expanded;
  const rendererContext: StudioExpressionSourceRendererContext | undefined = source ? {
    expressionType,
    value: sourceValue,
    metadata: {},
    isSensitive: !!source.isSensitive,
    surface: "expanded"
  } : undefined;

  return (
    <>
      {source && Renderer && rendererContext ? (
        <ExpressionSourceRendererBoundary fallback={fallback}>
          <Renderer context={rendererContext} />
        </ExpressionSourceRendererBoundary>
      ) : fallback ?? <p>No authored source is available for this pinned Source Reference.</p>}
      {!row.compiledBinding ? (
        <p className="wf-instance-note">No compiled binding is available.</p>
      ) : compiledBindingShown ? (
        <details>
          <summary>Compiled binding ({row.compiledBinding.source || "Unknown"})</summary>
          <GenericExpressionSource expressionType={row.compiledBinding.source || "Unknown"} value={compiledBindingDetails(row.compiledBinding)} expanded />
        </details>
      ) : <p className="wf-instance-note">The compiled binding of a masked input is not shown.</p>}
    </>
  );
}

class ExpressionSourceRendererBoundary extends Component<{ children: ReactNode; fallback: ReactNode }, { failed: boolean }> {
  state = { failed: false };

  static getDerivedStateFromError() {
    return { failed: true };
  }

  render() {
    return this.state.failed ? this.props.fallback : this.props.children;
  }
}

function resolveExpressionSourceRenderer(
  expressionEditors: StudioExpressionEditorContribution[],
  row: InputInspectionRow,
  expressionType: string
) {
  const descriptor = row.declaration ?? {
    name: row.name,
    displayName: row.name,
    typeName: row.declaredType || "System.Object",
    referenceKey: row.inputKey
  };
  const context = {
    syntax: expressionType,
    surface: "expanded" as const,
    descriptor,
    activity: null,
    expressionDescriptors: [],
    readOnly: true
  };

  return expressionEditors.find(editor => {
    if (!editor.sourceRenderer) return false;
    try {
      return editor.supports(context);
    } catch {
      return false;
    }
  });
}

function GenericExpressionSource({ expressionType, value, expanded = false }: { expressionType: string; value: unknown; expanded?: boolean }) {

  const text = formatCapturedPayload(value);
  const bounded = text.length > 4_000 ? `${text.slice(0, 3_997)}...` : text;
  return (
    <div className="wf-input-inspection-expression">
      <small>{expressionType || "Unknown expression"}</small>
      {expanded && (bounded.includes("\n") || bounded.length > 160) ? <pre>{bounded}</pre> : <code>{bounded}</code>}
    </div>
  );
}

function compiledBindingDetails(binding: ExecutableGraphNodeFacts["inputBindings"][number]) {
  const { inputName: _inputName, inputKey: _inputKey, summary: _summary, ...details } = binding;
  return details;
}

function isProtectedSourceAccess(access: string | null | undefined) {
  if (!access) return false;
  const normalized = access.toLowerCase();
  return normalized !== "visible" && normalized !== "allowed";
}

function formatInputInspectionState(state: InputInspectionState) {
  const labels: Record<InputInspectionState, string> = {
    missingDeclaration: "Declaration unavailable",
    missingAuthoredSource: "Authored source unavailable",
    missingCompiledBinding: "Compiled binding unavailable",
    noEvaluation: "No evaluation data recorded",
    orphanEvidence: "Unmatched run data",
    compiledOnly: "Compiled source only",
    sourceUnavailable: "Source unavailable",
    duplicateKey: "Duplicate input key",
    legacyIdentity: "Legacy name-only identity",
    redacted: "Redacted",
    permissionHidden: "Permission hidden",
    unavailable: "Unavailable"
  };
  return labels[state];
}

function WorkflowActivityValueEvidence({
  state,
  subject,
  title,
  loadingText,
  failureText,
  emptyText,
  recordingHint
}: {
  state: ActivityExecutionInspectionState;
  subject: "ActivityInput" | "ActivityOutput";
  title: string;
  loadingText: string;
  failureText: string;
  emptyText: string;
  recordingHint?: string;
}) {

  if (state.status === "idle") return null;

  if (state.status === "loading") {
    return (
      <section className="wf-instance-section">
        <h4>{title}</h4>
        <p>{loadingText}</p>
      </section>
    );
  }

  if (state.status === "failed") {
    return (
      <section className="wf-instance-section">
        <h4>{title}</h4>
        <p>{failureText}</p>
        {state.error ? <p className="wf-instance-note">{state.error}</p> : null}
      </section>
    );
  }

  const recorded = state.inspection?.valueSnapshots ?? [];
  const snapshots = recorded.filter(snapshot => snapshot.subject === subject);
  if (snapshots.length === 0) {
    return (
      <section className="wf-instance-section">
        <h4>{title}</h4>
        <p>{emptyText}{recorded.length === 0 && recordingHint ? ` ${recordingHint}` : null}</p>
      </section>
    );
  }

  const captureModes = [...new Set(snapshots.map(snapshot => snapshot.captureMode))];
  const homogeneousCaptureMode = captureModes.length === 1;

  return (
    <section className="wf-instance-section">
      <header className="wf-runtime-evidence-heading">
        <h4>
          {title}
          <span className="wf-runtime-evidence-count" aria-label={`${snapshots.length} ${title.toLowerCase()}`}>
            {snapshots.length}
          </span>
        </h4>
        <span className="wf-runtime-capture-mode">{homogeneousCaptureMode ? formatCaptureMode(captureModes[0]!) : "Mixed capture modes"}</span>
      </header>
      <div className={`wf-runtime-input-list${subject === "ActivityOutput" ? " wf-activity-output-list" : ""}`} role="list">
        {snapshots.map(snapshot => (
          <RuntimeValueEvidenceCard
            key={snapshot.evidenceId}
            snapshot={snapshot}
            showCaptureMode={!homogeneousCaptureMode}
          />
        ))}
      </div>
    </section>
  );
}

