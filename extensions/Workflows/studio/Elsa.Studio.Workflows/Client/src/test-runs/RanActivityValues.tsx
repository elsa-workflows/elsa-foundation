import type { StudioEndpointContext, StudioExpressionEditorContribution } from "@elsa-workflows/studio-sdk";
import { findExecutableNodeFacts, type ExecutableActivityGraph } from "../executables/executableGraph";
import { ChildExecutionBrowser } from "../runs/activities/ActivityExecutionBrowser";
import { WorkflowActivityExecutionDetails } from "../runs/activities/WorkflowActivityExecutionDetails";
import type { ActivityCatalogItem, ActivityExecutionStateSummary } from "../workflow-model/workflowTypes";
import type { PreparedAttachedExecution } from "./prepareAttachedExecution";
import type { RanActivity } from "./ranActivityTree";
import { runActivityLabel } from "./runActivityLabel";

/** What one activity of the list of what ran recorded. */
export function RanActivityValues({ context, activity: { execution, children }, graph, catalog, expressionEditors, prepared, refreshKey, onEnter, onIncident }: {
  context: StudioEndpointContext;
  activity: RanActivity;
  graph: ExecutableActivityGraph;
  catalog: ActivityCatalogItem[];
  expressionEditors: StudioExpressionEditorContribution[];
  prepared?: PreparedAttachedExecution;
  refreshKey: number;
  /** Opens a step inside a reusable activity. */
  onEnter(execution: ActivityExecutionStateSummary, position: number): void;
  onIncident(execution: ActivityExecutionStateSummary): void;
}) {
  return <WorkflowActivityExecutionDetails key={execution.activityExecutionId} compact context={context} activity={execution} activityCatalog={catalog}
    executableNodeFacts={findExecutableNodeFacts(graph, execution)} prepared={prepared} expressionEditors={expressionEditors} refreshKey={refreshKey}
    childExecutions={children.length ? null : <ChildExecutionBrowser context={context} execution={execution} refreshKey={refreshKey}
      labelFor={runActivityLabel(graph, catalog)} onEnter={entry => onEnter(entry.execution, entry.position)} onIncident={onIncident} />} />;
}
