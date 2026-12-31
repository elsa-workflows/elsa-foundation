import React from "react";
import { Activity } from "lucide-react";
import { CopyableIdentifier, StudioButton, StudioCollectionPage, StudioTimestamp } from "@elsa-workflows/studio-ui";
import { WorkflowStatusBadge } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/shared/WorkflowStatusBadge";
import type { Snapshot } from "./RunHistory";

type Report = Snapshot["report"];

export function runStatus(report: Report) {
  if (report.status === "Finished") return "Completed";
  if (report.status !== "Running") return report.status;
  if (report.task || report.tasks?.length) return "Awaiting approval";
  return report.waiting ? "Waiting for timer" : report.status;
}

export type RunFilter = { query: string; status: string };
export function RunList({items, draft, busy, error, filter, change, back, open, refresh}: {
  items: Snapshot[]; draft?: boolean; busy: boolean; error: string;
  filter: RunFilter; change(value: RunFilter): void; back(): void; open(run: string): void; refresh(): Promise<void>;
}) {
  const {query, status} = filter;
  const reports = items.map(item => item.report);
  const statuses = [...new Set(reports.map(runStatus).concat(status).filter(Boolean))].sort();
  const matches = reports.filter(report => (!status || runStatus(report) === status) &&
    [report.definition, report.run, report.artifact, report.task?.reference, report.history[0]?.step.reference]
      .some(text => text?.toLowerCase().includes(query.trim().toLowerCase())));
  const title = draft ? "Draft runs" : "Runs";
  return <section className="es-history es-run-list" aria-label={title}>
    <StudioCollectionPage title={title} description={draft ? "Runs of unpublished ElsaScript drafts." : "Runs of published ElsaScript workflows."}
      resource={{singular:"run", plural:"runs"}} loading={busy} error={error || null} onRefresh={refresh}
      items={matches} getKey={r=>r.run} onOpen={r=>open(r.run)}
      secondaryActions={<StudioButton onClick={back}>Back to editor</StudioButton>}
      search={{value:query, onChange:value=>change({...filter, query:value}), placeholder:"Search workflows or run IDs"}}
      filters={[{label:"Status", value:status, onChange:value=>change({...filter, status:value}),
        options:statuses.map(value=>({value,label:value}))}]}
      empty={{icon:<Activity size={20}/>, description:draft ? "Run a draft to see it here." : "Run a published workflow to see it here."}}
      columns={[
        {id:"workflow",header:"Workflow", render:r=><button type="button" className="studio-row-link es-open-run" onClick={()=>open(r.run)}>{r.definition}</button>,
          detail:r=>r.history[0]?.step.reference ?? r.task?.reference},
        {id:"started",header:"Started",render:r=>r.startedAt ? <StudioTimestamp value={r.startedAt} format="short"/> : "Unavailable"},
        {id:"status",header:"Status",kind:"status",render:r=><WorkflowStatusBadge status={runStatus(r)}/>},
        {id:"version",header:"Version",priority:"low",render:r=>r.version},
        {id:"id",header:"Run ID",priority:"low",render:r=><CopyableIdentifier label="Run ID" labelPlacement="external" value={r.run}/>}
      ]}/>
  </section>;
}
