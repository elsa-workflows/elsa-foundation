import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioAlert, StudioButton, StudioLoadingStatus } from "@elsa-workflows/studio-ui";
import { Check, CircleAlert, Clock, LoaderCircle } from "lucide-react";
import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { findExecutableGraphNodeId, type ExecutableActivityGraph } from "../executables/executableGraph";
import { isFaultedActivityExecution, isRunningActivityExecution, isWaitingActivityExecution } from "../runs/history/RunActivitiesTimeline";
import { useHistoryResource } from "../runs/history/useHistoryResource";
import type { ActivityCatalogItem, ActivityExecutionStateSummary } from "../workflow-model/workflowTypes";
import { buildRanActivityTree, type RanActivity } from "./ranActivityTree";
import { readRanActivities, shownCount } from "./readRanActivities";
import { runActivityLabel } from "./runActivityLabel";
import "./ranActivities.css";

/** The activities of this design that ran, inside the containers that ran them. The values of an activity open under its name. */
export function RanActivities({ context, workflowExecutionId, graph, isInDesign, catalog, refreshKey, active, selectedId, selectedNodeId, onSelect, valuesOpen, onValuesOpenChange, renderValues, children }: {
  context: StudioEndpointContext;
  workflowExecutionId: string;
  graph: ExecutableActivityGraph;
  /** An activity inside a reusable activity has no place in this design. */
  isInDesign(execution: ActivityExecutionStateSummary): boolean;
  catalog: ActivityCatalogItem[];
  refreshKey: number;
  /** The list is not refreshed while nobody can see it. */
  active: boolean;
  selectedId?: string;
  selectedNodeId: string | null;
  onSelect(execution: ActivityExecutionStateSummary): void;
  valuesOpen: boolean;
  onValuesOpenChange(open: boolean): void;
  renderValues(activity: RanActivity): ReactNode;
  /** The values of a selection that this list doesn't have. */
  children?: ReactNode;
}) {
  const openId = useRef<string | undefined>(undefined);
  const [shownRefreshKey, setShownRefreshKey] = useState(refreshKey);
  const ran = useHistoryResource(context, workflowExecutionId, signal => readRanActivities(context, workflowExecutionId, signal, openId.current), shownRefreshKey);
  const nodeIdOf = (execution: ActivityExecutionStateSummary) => findExecutableGraphNodeId(graph, execution);
  const partial = ran.value?.partial === true;
  // The root is the workflow itself.
  const rootId = graph.factsByNodeId.size > 1 ? graph.root.nodeId : undefined;
  const executions = ran.value?.executions.filter(execution => nodeIdOf(execution) !== rootId && isInDesign(execution));
  const labelFor = runActivityLabel(graph, catalog);

  // The editor confirms a choice after it has read where the execution belongs. The list doesn't wait for that.
  const [chosenId, setChosenId] = useState<string>();
  const ofSelectedNode = executions?.filter(execution => nodeIdOf(execution) === selectedNodeId) ?? [];
  const current = selectedId ? executions?.find(execution => execution.activityExecutionId === selectedId)
    : ofSelectedNode.find(execution => execution.activityExecutionId === chosenId) ?? (ofSelectedNode.length === 1 ? ofSelectedNode[0] : undefined);
  const currentId = current?.activityExecutionId;
  const isCurrent = (execution: ActivityExecutionStateSummary) => currentId ? execution.activityExecutionId === currentId
    : !selectedId && nodeIdOf(execution) === selectedNodeId;

  // New steps push the oldest ones out of a long list. The step that is being read stays.
  useEffect(() => { openId.current = valuesOpen ? selectedId ?? chosenId ?? currentId : undefined; }, [chosenId, currentId, selectedId, valuesOpen]);
  useEffect(() => { if (active) setShownRefreshKey(refreshKey); }, [active, refreshKey]);

  const list = useRef<HTMLOListElement>(null);
  const focusInRest = useRef(false);
  const firstCurrentId = currentId ?? (selectedId ? undefined : ofSelectedNode[0]?.activityExecutionId);
  useLayoutEffect(() => {
    const button = firstCurrentId ? list.current?.querySelector<HTMLElement>(`[data-execution-id="${CSS.escape(firstCurrentId)}"]`) : null;
    button?.scrollIntoView({ block: "nearest" });
    // Choosing an execution below the list opens it in the list, and takes the pressed button away.
    if (currentId && focusInRest.current) button?.focus({ preventScroll: true });
    focusInRest.current = false;
  }, [currentId, firstCurrentId, valuesOpen]);

  const renderItems = (activities: RanActivity[]) => activities.map(activity => {
    const { execution, round } = activity, id = execution.activityExecutionId;
    const open = id === currentId && valuesOpen;
    return <li key={id}>
      <button type="button" data-execution-id={id} aria-current={isCurrent(execution) || undefined} aria-expanded={open}
        onClick={() => {
          if (id === currentId) { onValuesOpenChange(!valuesOpen); return; }
          setChosenId(id);
          onSelect(execution);
        }}>
        <ExecutionState activity={activity} />
        <span className="wf-ran-activity-name">{labelFor(execution)}</span>
        {round && !partial ? <small>{round.number} of {round.count}</small> : null}
      </button>
      {open ? <div className="wf-ran-activity-values">{renderValues(activity)}</div> : null}
      {activity.children.length ? <ol>{renderItems(activity.children)}</ol> : null}
    </li>;
  });

  return <section className="wf-ran-activities" aria-label="What ran">
    <h4>What ran</h4>
    {ran.status === "loading" ? <StudioLoadingStatus>Loading what ran…</StudioLoadingStatus> : null}
    {ran.error ? <StudioAlert tone="danger">What ran could not be loaded. <StudioButton size="sm" onClick={ran.retry}>Try again</StudioButton></StudioAlert> : null}
    {partial ? <p>These are the last {shownCount} steps. Open the run to see all of them.</p> : null}
    {executions?.length === 0 && !partial ? <p>No activity of this design has run yet.</p> : null}
    {executions?.length ? <ol ref={list}>{renderItems(buildRanActivityTree(executions))}</ol> : null}
    {current || (ofSelectedNode.length && !selectedId && !partial) ? null
      : <div onFocus={() => { focusInRest.current = true; }} onBlur={() => { focusInRest.current = false; }}>{children}</div>}
  </section>;
}

function ExecutionState({ activity: { execution, children } }: { activity: RanActivity }) {
  const [Icon, state, label] = isFaultedActivityExecution(execution)
    ? children.some(child => isFaultedActivityExecution(child.execution))
      ? [CircleAlert, "faulted-inside", "A step inside failed"] as const : [CircleAlert, "faulted", "Failed"] as const
    : isWaitingActivityExecution(execution) ? [Clock, "waiting", "Waiting"] as const
    : isRunningActivityExecution(execution) ? [LoaderCircle, "running", "Running"] as const
    : execution.status === "Completed" ? [Check, "completed", "Ran"] as const
    : [Clock, "other", execution.status] as const;
  return <Icon size={14} role="img" aria-label={label} data-state={state} />;
}
