import { Locate } from "lucide-react";
import { useEffect, useMemo, useState } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioButton, StudioIconButton } from "@elsa-workflows/studio-ui";
import { capabilityIds, resolveCapabilityLink } from "../shared/capabilities";
import { shortTypeName } from "../shared/workflowFormatting";
import { accepts, placementReason, usePlacementReport, type PlacementScope } from "../canvas/activityPlacement";
import { canonicalizeStateForWire } from "../workflow-model/activityInputWire";
import type { ActivityNode, ActivityPresentationRecord } from "../workflow-model/workflowTypes";
import "./activityExecution.css";

type Answer = "Yes" | "No" | "Unknown";
type Claim = { provider: string; answer: Answer; reason: string };
type Step = {
  nodeId?: string;
  type?: string;
  slot?: string;
  depth: number;
  answer: Answer;
  reason: string;
  conflict: boolean;
  claims: Claim[];
};
type Characteristic = {
  key: string;
  name: string;
  description: string;
  answer: Answer;
  hasConflict: boolean;
  steps: Step[];
};
type Report = { characteristics: Characteristic[] };
type Props = { context: StudioEndpointContext; activity: ActivityNode; label: string; placementPath?: PlacementScope[]; names?: ActivityPresentationRecord[]; reveal(nodeId: string): void };

const relation = "activity-inspection";

export { useActivityInspection } from "./useActivityInspection";

export function executionTabs(available: boolean, active: boolean, props: Props) {
  return available ? [{
    id: "execution" as const, label: "Execution",
    content: active ? <ActivityExecution key={props.activity.nodeId} {...props} /> : null
  }] : [];
}

export function ActivityExecution({ context, activity, label, names, reveal, placementPath }: Props) {
  const placement = usePlacementReport(context, placementPath ?? [], placementPath?.length
    ? [canonicalizeStateForWire({ rootActivity: activity }).rootActivity!] : []);
  const decision = placement.report?.decisions[0];
  const [attempt, retry] = useState(0);
  const request = useMemo(() => ({ context, activity, attempt }), [context, activity, attempt]);
  const [result, setResult] = useState<{ request: typeof request; report?: Report }>();
  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    async function inspect() {
      try {
        const path = await resolveCapabilityLink(request.context, capabilityIds.workflowDesign, relation);
        if (signal.aborted) return;
        const body = { activity: canonicalizeStateForWire({ rootActivity: request.activity }).rootActivity };
        const report = await request.context.http.postJson<Report>(path, body, { signal });
        if (!signal.aborted) setResult({ request, report });
      } catch {
        if (!signal.aborted) setResult({ request });
      }
    }
    void inspect();
    return () => controller.abort();
  }, [request]);

  if (result?.request !== request) return <p role="status">Inspecting activity…</p>;
  if (!result.report) return <div className="wf-inspector-section">
    <p role="alert">Couldn’t inspect this activity. Check your connection and access to workflow design.</p>
    <StudioButton size="sm" onClick={() => retry(value => value + 1)}>Try again</StudioButton>
  </div>;
  if (!result.report.characteristics.length) return <p role="status">This host has no execution characteristics to report.</p>;

  const labels = new Map(names?.map(record => [record.nodeId, record.displayName?.trim()]));
  return <div className="wf-inspector-section wf-execution">
    {placement.failed && <StudioButton size="sm" onClick={placement.retry}>Retry placement check</StudioButton>}
    {placement.report?.requirements.length && decision ? <section aria-label="Placement">
      <h4>{accepts(decision) ? "Fits this slot" : "Cannot use here"}</h4>
      <p>{placement.report.requirements.join(" ")} {placementReason(decision)}</p>
    </section> : null}
    {result.report.characteristics.slice().sort((a, b) => Number(b.key === "elsa.may-suspend") - Number(a.key === "elsa.may-suspend"))
      .map((item, index) => <details className="wf-execution-fact" key={item.key} open={index === 0}>
      <summary>
        <span className="wf-execution-heading">
          <strong>{item.name}</strong>
          <AnswerChip answer={item.answer} conflict={item.hasConflict && item.answer === "Unknown"} />
        </span>
      </summary>
      <p>{item.key === "elsa.may-suspend" ? suspensionSummary(item) : item.description}</p>
      {item.hasConflict && <p role="note">Providers disagree. A host administrator can review the sources below.</p>}
      {item.steps.length > 1 && <h5>Each activity on its own</h5>}
      <ol aria-label="Activity contributions">
        {item.steps.map((step, index) => {
          const title = index === 0 ? label : (step.nodeId && labels.get(step.nodeId)) || shortTypeName(step.type) || "Unknown activity";
          const branch = step.slot === "Sequence.Activities" ? undefined : shortTypeName(step.slot);
          const nodeId = step.nodeId;
          return <li key={index} style={{ marginInlineStart: Math.min(step.depth, 4) * 12 }}>
            <div className="wf-execution-heading">
              <strong>{branch && <span className="wf-muted">{branch} · </span>}{title}</strong>
              {item.steps.length > 1 && <AnswerChip answer={step.answer} conflict={step.conflict} />}
            </div>
            <p>{step.reason}</p>
            <div className="wf-execution-actions">
              {index > 0 && nodeId && <StudioIconButton variant="ghost" size="sm" aria-label={`Show ${title} on canvas`}
                onClick={() => reveal(nodeId)}><Locate size={15} aria-hidden="true" /></StudioIconButton>}
              {step.claims.length > 0 && <details>
                <summary>{step.claims.length === 1 ? "Source" : "Sources"}</summary>
                {step.claims.map(claim => <div key={claim.provider}>
                  <strong>{claim.provider}</strong>
                  {step.claims.length > 1 && <p>{claim.answer} · {claim.reason}</p>}
                </div>)}
              </details>}
            </div>
          </li>;
        })}
      </ol>
    </details>)}
  </div>;
}

function suspensionSummary(item: Characteristic) {
  if (item.answer === "Unknown") return "There isn’t enough evidence to rule out a wait.";
  if (item.answer === "No") return "This path can finish without a durable wait.";
  return "This path can pause the workflow and resume it later.";
}

function AnswerChip({ answer, conflict }: { answer: Answer; conflict: boolean }) {
  return <StatusChip tone={conflict || answer === "Unknown" ? "warning" : answer === "Yes" ? "info" : "neutral"}>
    {conflict ? "Conflict" : answer}
  </StatusChip>;
}
