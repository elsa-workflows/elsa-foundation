import { findExecutableNodeFacts, type ExecutableActivityGraph } from "../executables/executableGraph";
import { resolveRuntimeActivityLabel } from "../runs/activities/runtimeActivityDisplay";
import type { ActivityCatalogItem, ActivityExecutionStateSummary } from "../workflow-model/workflowTypes";

/** Names an activity of a run as the tested design does. */
export function runActivityLabel(graph: ExecutableActivityGraph, catalog: ActivityCatalogItem[]) {
  return (execution: ActivityExecutionStateSummary) => resolveRuntimeActivityLabel(
    findExecutableNodeFacts(graph, execution)?.presentation,
    catalog.find(item => item.activityTypeKey === execution.activityType), execution.activityType);
}
