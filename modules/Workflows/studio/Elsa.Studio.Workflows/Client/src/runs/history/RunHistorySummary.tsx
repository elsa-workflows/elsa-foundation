import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import type { ActivityExecutionStateSummary, WorkflowInstanceSummary } from "../../workflow-model/workflowTypes";
import { formatDuration } from "../../shared/workflowFormatting";

export function RunHistorySummary({ instance, name, activities }: {
  instance: WorkflowInstanceSummary; name: string; activities: ActivityExecutionStateSummary[];
}) {
  useStudioTimeZone();
  const waiting = activities.filter(activity => activity.status === "Suspended").length;
  const terminal = ["Completed", "Faulted", "Cancelled", "Aborted"].includes(instance.status);
  const elapsed = formatDuration(instance.startedAt, instance.completedAt ?? instance.updatedAt);
  return <header className="wf-history-run-summary" aria-label="Run history summary">
    <div><h2>{name}</h2><span className="wf-history-badge">{instance.status}</span></div>
    <p>{elapsed ? <>Elapsed {elapsed}{!instance.completedAt ? " at last observation" : ""}. </> : null}Elapsed includes waiting. Active execution time is not recorded.</p>
    {!terminal && waiting ? <p>{waiting === 1 ? "1 activity was" : `${waiting} activities were`} waiting at the last observation.</p> : null}
  </header>;
}
