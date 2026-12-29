import type { ActivityExecutionStateSummary } from "../workflow-model/workflowTypes";

export interface RanActivity {
  execution: ActivityExecutionStateSummary;
  children: RanActivity[];
  /** Which time this is, when the same activity ran more than once in the same container. */
  round?: { number: number; count: number };
}

/** Puts executions, in the order in which they started, inside the execution that ran them. */
export function buildRanActivityTree(executions: readonly ActivityExecutionStateSummary[]): RanActivity[] {
  const byId = new Map<string, RanActivity>(executions.map(execution => [execution.activityExecutionId, { execution, children: [] }]));
  const roots: RanActivity[] = [];
  for (const activity of byId.values()) (byId.get(activity.execution.parentActivityExecutionId ?? "")?.children ?? roots).push(activity);
  for (const siblings of [roots, ...[...byId.values()].map(activity => activity.children)]) numberRounds(siblings);
  return roots;
}

function numberRounds(siblings: RanActivity[]) {
  const byNode = new Map<string, RanActivity[]>();
  for (const activity of siblings) {
    const rounds = byNode.get(activity.execution.executableNodeId);
    if (rounds) rounds.push(activity);
    else byNode.set(activity.execution.executableNodeId, [activity]);
  }
  for (const rounds of byNode.values()) {
    if (rounds.length > 1) rounds.forEach((activity, index) => { activity.round = { number: index + 1, count: rounds.length }; });
  }
}
