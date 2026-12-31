import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { useEffect, useState } from "react";
import "./IncidentNextStep.css";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { CopyableIdentifier } from "@elsa-workflows/studio-ui";
import { getDefinition } from "../../workflow-model/workflowDesignApi";
import { isActiveIncident } from "../workflowRuntimeOverlays";
import { hasUnattributedChildDefinition } from "../workflowInstanceInspection";
import { describeUnavailableRetry } from "./parkRecoveryApi";
import type { IncidentStateSummary, WorkflowInstanceSummary } from "../../workflow-model/workflowTypes";
import { WorkflowStatusBadge } from "../../shared/WorkflowStatusBadge";

export interface DefinitionAccessObservation {
  context: StudioEndpointContext | null;
  definitionId: string | null;
  status: "checking" | "readable" | "unconfirmed";
}

export function canReviewDefinition(
  observation: DefinitionAccessObservation,
  context: StudioEndpointContext | undefined,
  definitionId: string | null | undefined
) {
  const exactDefinitionId = definitionId?.trim() || null;
  return !!exactDefinitionId
    && observation.context === context
    && observation.definitionId === exactDefinitionId
    && observation.status === "readable";
}

export function useDefinitionReviewAccess(
  context: StudioEndpointContext | undefined,
  definitionId: string | null | undefined,
  enabled = true
): DefinitionAccessObservation {
  const exactDefinitionId = definitionId?.trim() || null;
  const [observation, setObservation] = useState<DefinitionAccessObservation>({
    context: null,
    definitionId: null,
    status: "unconfirmed"
  });

  useEffect(() => {
    let active = true;
    if (!enabled || !context || !exactDefinitionId) {
      setObservation({ context: context ?? null, definitionId: exactDefinitionId, status: "unconfirmed" });
      return () => { active = false; };
    }

    setObservation({ context, definitionId: exactDefinitionId, status: "checking" });
    void getDefinition(context, exactDefinitionId).then(details => {
      if (!active) return;
      setObservation({
        context,
        definitionId: exactDefinitionId,
        status: details?.definition?.id === exactDefinitionId ? "readable" : "unconfirmed"
      });
    }, () => {
      if (active) setObservation({ context, definitionId: exactDefinitionId, status: "unconfirmed" });
    });

    return () => { active = false; };
  }, [context, enabled, exactDefinitionId]);

  if (!enabled) return { context: context ?? null, definitionId: exactDefinitionId, status: "unconfirmed" };
  if (observation.context !== context || observation.definitionId !== exactDefinitionId) {
    return { context: context ?? null, definitionId: exactDefinitionId, status: exactDefinitionId && context ? "checking" : "unconfirmed" };
  }
  return observation;
}

export function IncidentNextStep({
  context,
  summary,
  incident,
  waitsForRetry,
  onOpenDefinition,
  definitionAccess: suppliedDefinitionAccess
}: {
  context?: StudioEndpointContext;
  summary?: WorkflowInstanceSummary | null;
  incident: IncidentStateSummary;
  /** The run goes on without the failed activity, which somebody can retry from the run's header. */
  waitsForRetry?: boolean;
  onOpenDefinition?(definitionId: string): void;
  definitionAccess?: DefinitionAccessObservation;
}) {
  useStudioTimeZone();
  const sameRun = !!summary && incident.workflowExecutionId === summary.workflowExecutionId;
  const unattributedChildDefinition = sameRun && hasUnattributedChildDefinition(summary);
  const definitionId = sameRun && !unattributedChildDefinition ? summary?.definitionId?.trim() || null : null;
  const runHasEnded = sameRun && !!summary
    && ["completed", "faulted", "cancelled", "canceled"].includes(summary.status.trim().toLowerCase());
  const localDefinitionAccess = useDefinitionReviewAccess(context, definitionId, !suppliedDefinitionAccess);
  const definitionAccess = suppliedDefinitionAccess ?? localDefinitionAccess;

  const canReview = canReviewDefinition(definitionAccess, context, definitionId);
  const hasCurrentObservation = definitionAccess.context === context && definitionAccess.definitionId === definitionId;
  const checkingDefinition = !!definitionId && !!context
    && (!hasCurrentObservation || definitionAccess.status === "checking");

  let nextStep: string;
  if (!summary) {
    nextStep = "The current run context is unavailable here. Inspect this incident's recorded data or reopen its run for guidance.";
  } else if (!sameRun) {
    nextStep = "This incident does not match the run currently open. Its run guidance is unavailable here.";
  } else if (!isActiveIncident(incident)) {
    nextStep = "This incident is historical. Review its recorded outcome and the current run status before taking any action.";
  } else if (runHasEnded && summary) {
    nextStep = `This run has ended (${summary.status}). Review its recorded outcome; do not start another action from this incident.`;
  } else if (waitsForRetry) {
    nextStep = "The activity failed and waits for a retry. Fix the cause, then retry it at the top of this run.";
  } else if (summary.needsAttention && summary.canManage === false) {
    nextStep = describeUnavailableRetry(summary.runKind);
  } else if (!incident.isBlocking) {
    nextStep = "This incident is active but does not block the run. Review its exact activity data or recorded inputs before changing the workflow.";
  } else {
    nextStep = "This incident blocks the run. Inspect the run data or share the incident with an operator.";
  }

  return (
    <section className="wf-incident-next-step" aria-labelledby="wf-incident-next-step-title">
      <h4 id="wf-incident-next-step-title">Next step</h4>
      {sameRun && summary ? (
        <p className="wf-incident-next-step-run"><span>Current run</span> <WorkflowStatusBadge status={summary.status} subStatus={summary.subStatus} /></p>
      ) : null}
      <p className="wf-incident-next-step-copy">{nextStep}</p>
      {unattributedChildDefinition ? <p>Source definition is unavailable for this child run. Inspect its recorded run data or the parent dispatch.</p> : null}
      {definitionId ? (
        <div className="wf-incident-next-step-definition">
          <CopyableIdentifier label="Definition ID" value={definitionId} />
          {canReview && onOpenDefinition ? (
            <>
              <button type="button" className="wf-incident-next-step-open-definition" onClick={() => onOpenDefinition(definitionId)}>
                Review workflow definition
              </button>
              <p>This run keeps using the workflow version it started with. Definition changes affect future runs.</p>
            </>
          ) : checkingDefinition ? (
            <p role="status">Checking whether this definition is available to review.</p>
          ) : (
            <p>Definition access could not be confirmed here. Inspect the current run data or copy and share this incident.</p>
          )}
        </div>
      ) : null}
    </section>
  );
}
