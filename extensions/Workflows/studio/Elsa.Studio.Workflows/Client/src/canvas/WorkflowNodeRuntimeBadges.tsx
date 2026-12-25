import type { WorkflowNodeData } from "../workflow-model/workflowAdapter";
import { RuntimeIncidentAction } from "../runs/operations/RuntimeIncidentAction";
import { WorkflowStatusBadge } from "../shared/WorkflowStatusBadge";

/** Shared runtime status and incident cues for workflow activity cards. */
export function WorkflowNodeRuntimeBadges({
  data,
  className = "",
  includeStatus = true
}: {
  data: WorkflowNodeData;
  className?: string;
  includeStatus?: boolean;
}) {
  const runtime = data.runtime;
  if (!runtime) return null;
  const status = includeStatus ? runtime.status : null;
  if (!status && !runtime.primaryIncidentId && !runtime.containedPrimaryIncidentId) return null;

  return (
    <div className={["wf-node-runtime-strip", className].filter(Boolean).join(" ")}>
      {status ? <WorkflowStatusBadge status={status} /> : null}
      <RuntimeIncidentAction runtime={runtime} onOpenIncident={data.onIncidentClick} activityLabel={data.label} />
    </div>
  );
}
