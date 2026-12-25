import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { formatStudioDate } from "@elsa-workflows/studio-sdk";
import "./WorkflowInstanceTimeline.css";
import { workflowStateEffectLabels } from "../workflowInstanceInspection";
import { useMemo } from "react";
import { resolveRuntimeActivityLabel as resolveActivityLabel } from "../activities/runtimeActivityDisplay";
import { findExecutableNodeFacts, type ExecutableActivityGraph } from "../../executables/executableGraph";
import { resolveActivityIcon, resolveActivityIconFallback } from "../../activities/activityIcons";
import { renderActivityIcon } from "../../activities/activityIconView";
import { formatDuration, shortTypeName } from "../../shared/workflowFormatting";
import { Undo2 } from "lucide-react";
import { isCompensationHandlerExecution } from "../../compensation/compensationRuntime";
import type { ActivityCatalogItem, ActivityExecutionStateSummary } from "../../workflow-model/workflowTypes";

export function WorkflowExecutionTimeline({ activities, activityCatalog, executableGraph, selectedEvidenceId = null, onSelectEvidence }: {
  activities: ActivityExecutionStateSummary[];
  activityCatalog: ActivityCatalogItem[];
  executableGraph?: ExecutableActivityGraph | null;
  selectedEvidenceId?: string | null;
  onSelectEvidence?(evidenceId: string): void;
}) {
  useStudioTimeZone();
  const catalogByTypeKey = useMemo(
    () => new Map(activityCatalog.map(item => [item.activityTypeKey, item])),
    [activityCatalog]
  );
  const ordered = useMemo(() => sortExecutionTimeline(activities), [activities]);

  if (ordered.length === 0) {
    return <div className="wf-empty wf-timeline-empty">No activity executions recorded yet.</div>;
  }

  return (
    <ol className="wf-timeline" aria-label="Execution timeline">
      {ordered.map(activity => {
        const catalogItem = catalogByTypeKey.get(activity.activityType);
        const presentation = findExecutableNodeFacts(executableGraph, activity)?.presentation;
        const icon = resolveActivityIcon(catalogItem);
        const label = resolveActivityLabel(presentation, catalogItem, activity.activityType);
        const typeName = shortTypeName(activity.activityType) ?? activity.activityType;
        const timestamp = formatClockTime(activity.startedAt ?? activity.scheduledAt);
        const duration = formatDuration(activity.startedAt, activity.completedAt);
        const compensation = isCompensationHandlerExecution(activity);
        return (
          <li key={activity.activityExecutionId}>
            <button
              type="button"
              className="wf-timeline-entry"
              data-selected={activity.activityExecutionId === selectedEvidenceId}
              data-compensation={compensation || undefined}
              onClick={() => onSelectEvidence?.(activity.activityExecutionId)}
            >
              <span className="wf-timeline-icon wf-activity-icon" data-icon={icon} aria-hidden="true">{renderActivityIcon(icon, resolveActivityIconFallback(catalogItem))}</span>
              <span className="wf-timeline-body">
                <strong title={label}>{label}</strong>
                <small title={typeName}>{typeName}</small>
                {workflowStateEffectLabels(activity.workflowStateEffects).length > 0
                  ? <small className="wf-timeline-effect">Committed changes: {workflowStateEffectLabels(activity.workflowStateEffects).join(", ")}</small> : null}
                {activity.workflowStateEffectReceipts?.map((receipt, index) => <small className="wf-timeline-effect" key={index}>{receipt.transition === "Suspension" ? "Suspension" : "Completion"} accepted {formatClockTime(receipt.acceptedAt)}: {workflowStateEffectLabels(receipt.kinds).join(", ")}</small>)}
                {compensation ? <small className="wf-timeline-tag"><Undo2 size={11} aria-hidden="true" /> Compensation</small> : null}
              </span>
              <span className="wf-timeline-meta">
                {timestamp ? <time>{timestamp}</time> : null}
                {duration ? <small>took {duration}</small> : null}
              </span>
              <WorkflowStatusPill status={activity.status} />
            </button>
          </li>
        );
      })}
    </ol>
  );
}

function WorkflowStatusPill({ status }: { status: string }) {

  const normalized = status.toLowerCase();
  const label = normalized === "completed" ? "OK" : status;
  return <span className="wf-status-badge wf-timeline-pill" data-status={normalized}>{label}</span>;
}

function sortExecutionTimeline(activities: ActivityExecutionStateSummary[]) {
  return activities
    .map((activity, index) => ({ activity, index }))
    .sort((left, right) => timelineSortKey(left.activity) - timelineSortKey(right.activity) || left.index - right.index)
    .map(entry => entry.activity);
}

function timelineSortKey(activity: ActivityExecutionStateSummary) {
  const value = activity.startedAt ?? activity.scheduledAt;
  const parsed = value ? Date.parse(value) : Number.NaN;
  return Number.isNaN(parsed) ? Number.MAX_SAFE_INTEGER : parsed;
}

function formatClockTime(value?: string | null) {
  if (!value) return "";
  const date = new Date(value);
  return Number.isNaN(date.getTime())
    ? ""
    : formatStudioDate(date);
}
