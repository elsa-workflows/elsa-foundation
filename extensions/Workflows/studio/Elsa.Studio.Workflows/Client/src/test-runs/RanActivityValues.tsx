import type { StudioEndpointContext, StudioExpressionEditorContribution } from "@elsa-workflows/studio-sdk";
import { StudioButton } from "@elsa-workflows/studio-ui";
import { ArrowLeft } from "lucide-react";
import { useLayoutEffect, useRef, useState } from "react";
import { findExecutableNodeFacts, type ExecutableActivityGraph } from "../executables/executableGraph";
import { ChildExecutionBrowser } from "../runs/activities/ActivityExecutionBrowser";
import { WorkflowActivityExecutionDetails } from "../runs/activities/WorkflowActivityExecutionDetails";
import type { ActivityCatalogItem, ActivityExecutionStateSummary } from "../workflow-model/workflowTypes";
import type { PreparedAttachedExecution } from "./prepareAttachedExecution";
import type { RanActivity } from "./ranActivityTree";
import { runActivityLabel } from "./runActivityLabel";

/** What one activity of the list of what ran recorded. The steps inside a reusable activity open here, because they have no place in the design. */
export function RanActivityValues({ context, activity, graph, catalog, expressionEditors, prepared, refreshKey }: {
  context: StudioEndpointContext;
  activity: RanActivity;
  graph: ExecutableActivityGraph;
  catalog: ActivityCatalogItem[];
  expressionEditors: StudioExpressionEditorContribution[];
  prepared?: PreparedAttachedExecution;
  refreshKey: number;
}) {
  const [inside, setInside] = useState<ActivityExecutionStateSummary[]>([]);
  const labelFor = runActivityLabel(graph, catalog);
  const path = [activity.execution, ...inside];
  const execution = path.at(-1)!;
  const container = path.at(-2);

  const region = useRef<HTMLDivElement>(null);
  const moved = useRef(false);
  // Entering a step and going back both take the pressed button away.
  useLayoutEffect(() => {
    if (moved.current) region.current?.focus();
    moved.current = false;
  }, [inside]);
  const move = (next: ActivityExecutionStateSummary[]) => { moved.current = true; setInside(next); };
  const enter = (child: ActivityExecutionStateSummary) => move([...inside, child]);

  return <div ref={region} className="wf-ran-activity-region" role="group" aria-label={labelFor(execution)} tabIndex={-1}>
    {container ? <header>
      <StudioButton size="sm" variant="ghost" onClick={() => move(inside.slice(0, -1))}><ArrowLeft size={14} aria-hidden="true" /> Back to {labelFor(container)}</StudioButton>
      <h5>{labelFor(execution)}</h5>
    </header> : null}
    <WorkflowActivityExecutionDetails key={execution.activityExecutionId} compact context={context} activity={execution} activityCatalog={catalog}
      executableNodeFacts={findExecutableNodeFacts(graph, execution)} prepared={container ? undefined : prepared} expressionEditors={expressionEditors} refreshKey={refreshKey}
      childExecutions={activity.children.length ? null : <ChildExecutionBrowser key={execution.activityExecutionId} context={context} execution={execution} refreshKey={refreshKey}
        labelFor={labelFor} onEnter={entry => enter(entry.execution)} onIncident={enter} />} />
  </div>;
}
