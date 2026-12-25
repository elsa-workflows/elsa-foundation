import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioAlert, StudioButton, StudioLoadingStatus } from "@elsa-workflows/studio-ui";
import { Check, CircleAlert, Clock, LoaderCircle } from "lucide-react";
import { findExecutableNodeFacts, type ExecutableActivityGraph } from "../executables/executableGraph";
import { isFaultedActivityExecution, isRunningActivityExecution, isWaitingActivityExecution } from "../runs/history/RunActivitiesTimeline";
import { useHistoryResource } from "../runs/history/useHistoryResource";
import { browseActivityExecutions } from "../runs/runtimeApi";
import type { ActivityCatalogItem, ActivityExecutionStateSummary } from "../workflow-model/workflowTypes";
import { runActivityLabel } from "./runActivityLabel";
import "./ranActivities.css";

const shownCount = 50;

/** The activities of this design that ran, in the order in which they started. */
export function RanActivities({ context, workflowExecutionId, graph, catalog, refreshKey, selectedId, selectedNodeId, onSelect }: {
  context: StudioEndpointContext;
  workflowExecutionId: string;
  graph: ExecutableActivityGraph;
  catalog: ActivityCatalogItem[];
  refreshKey: number;
  selectedId?: string;
  selectedNodeId: string | null;
  onSelect(execution: ActivityExecutionStateSummary): void;
}) {
  const ran = useHistoryResource(context, workflowExecutionId,
    signal => browseActivityExecutions(context, workflowExecutionId, { limit: shownCount }, signal), refreshKey);
  // The root is the workflow itself. Activities inside a reusable activity have no place in this design.
  const root = graph.factsByNodeId.size > 1 ? graph.factsByNodeId.get(graph.root.nodeId) : undefined;
  const items = ran.value?.items.map(item => item.execution).filter(execution => {
    const facts = findExecutableNodeFacts(graph, execution);
    return facts && facts !== root;
  });
  const labelFor = runActivityLabel(graph, catalog);

  return <section className="wf-ran-activities" aria-label="What ran">
    <h4>What ran</h4>
    {ran.status === "loading" ? <StudioLoadingStatus>Loading what ran…</StudioLoadingStatus> : null}
    {ran.error ? <StudioAlert tone="danger">What ran could not be loaded. <StudioButton size="sm" onClick={ran.retry}>Try again</StudioButton></StudioAlert> : null}
    {items?.length === 0 ? <p>No activity has run yet.</p> : null}
    {items?.length ? <ol>
      {items.map(execution => <li key={execution.activityExecutionId}>
        <button type="button" aria-current={(selectedId ? execution.activityExecutionId === selectedId : execution.authoredActivityId === selectedNodeId) || undefined}
          onClick={() => onSelect(execution)}>
          <ExecutionState execution={execution} />
          <span className="wf-ran-activity-name">{labelFor(execution)}</span>
        </button>
      </li>)}
    </ol> : null}
    {ran.value?.nextCursor ? <p>Not all steps are shown. Open the run to see all of them.</p> : null}
  </section>;
}

function ExecutionState({ execution }: { execution: ActivityExecutionStateSummary }) {
  const [Icon, state, label] = isFaultedActivityExecution(execution) ? [CircleAlert, "faulted", "Failed"] as const
    : isWaitingActivityExecution(execution) ? [Clock, "waiting", "Waiting"] as const
    : isRunningActivityExecution(execution) ? [LoaderCircle, "running", "Running"] as const
    : execution.status === "Completed" ? [Check, "completed", "Ran"] as const
    : [Clock, "other", execution.status] as const;
  return <Icon size={14} role="img" aria-label={label} data-state={state} />;
}
