import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { browseActivityExecutions } from "../runs/runtimeApi";
import type { ActivityExecutionStateSummary } from "../workflow-model/workflowTypes";

export const shownCount = 50;

/** Reads what ran. A long run answers with its last steps, together with the open step and the containers, which may have started earlier. */
export async function readRanActivities(context: StudioEndpointContext, workflowExecutionId: string, signal: AbortSignal, openId?: string) {
  const page = await browseActivityExecutions(context, workflowExecutionId, { limit: shownCount }, signal);
  const executions = page.items.map(item => item.execution);
  const requested = new Set(executions.map(execution => execution.activityExecutionId));
  for (let wanted = [openId, ...parentsOf(executions)]; page.previousCursor && wanted.length;) {
    const missing = new Set(wanted.flatMap(id => id && !requested.has(id) ? [id] : []));
    missing.forEach(id => requested.add(id));
    const pages = await Promise.all([...missing].map(id => browseActivityExecutions(context, workflowExecutionId, { anchorActivityExecutionId: id, limit: 1 }, signal)));
    const added = pages.flatMap(({ items }) => items.map(item => item.execution));
    executions.push(...added);
    wanted = parentsOf(added);
  }
  return { executions: executions.sort((a, b) => a.executionSequence - b.executionSequence), partial: Boolean(page.previousCursor) };
}

const parentsOf = (executions: ActivityExecutionStateSummary[]) => executions.map(execution => execution.parentActivityExecutionId);
