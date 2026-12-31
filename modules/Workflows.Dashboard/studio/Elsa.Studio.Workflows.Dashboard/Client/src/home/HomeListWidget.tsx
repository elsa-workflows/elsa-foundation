import React from "react";
import { ArrowRight, CheckCheck, CircleAlert, Pencil } from "lucide-react";
import type { StudioDashboardWidgetBodyProps } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioTimestamp } from "@elsa-workflows/studio-ui";
import { HomeLink } from "./HomeLink";
import { homePageSize, runStatusTone, type HomeRunSummary, type HomeWorkflowSummary, type NeedsAttentionSnapshot } from "./homeData";

const attentionRows = 3;

export function RecentWorkflowsWidget({ snapshot = [] }: StudioDashboardWidgetBodyProps<HomeWorkflowSummary[], unknown>) {
  return (
    <ul className="home-rows home-rows--workflows" aria-label="Recent workflows">
      {snapshot.map(item => <li key={item.id}>
        <HomeLink href={`/workflows/definitions?definition=${encodeURIComponent(item.id)}`}>
          <strong title={item.name}>{item.name}</strong>
          <PublicationState value={item.publicationState} />
          <StudioTimestamp value={item.lastModifiedAt ?? item.createdAt} format="short" invalidFallback="" />
        </HomeLink>
      </li>)}
    </ul>
  );
}

/** Published is what a workflow in use is, so only another state is worth a word. */
function PublicationState({ value }: { value?: string }) {
  const state = value?.toLowerCase();
  if (!state || state === "published") return null;
  return <span className="home-row-state">{state === "draft" ? <Pencil size={12} aria-hidden="true" /> : null}{value}</span>;
}

export function RecentRunsWidget({ snapshot = [] }: StudioDashboardWidgetBodyProps<HomeRunSummary[], unknown>) {
  return (
    <ul className="home-rows home-rows--runs" aria-label="Recent runs">
      {snapshot.map(run => <li key={run.id}>
        <HomeLink href={runHref(run)}>
          <strong title={runTitle(run)}>{runTitle(run)}</strong>
          <code title={run.id}>{run.id}</code>
          {run.status ? <StatusChip tone={runStatusTone(run.status)}>{run.status}</StatusChip> : null}
          <RunTime run={run} />
        </HomeLink>
      </li>)}
    </ul>
  );
}

/** The one colored block on Home when runs need someone, and a single quiet line when none does. */
export function NeedsAttentionWidget({ snapshot }: StudioDashboardWidgetBodyProps<NeedsAttentionSnapshot, unknown>) {
  if (!snapshot?.hasRuns) return null;
  const { runs } = snapshot;
  if (!runs.length) return <p className="home-all-clear" role="status"><CheckCheck size={16} aria-hidden="true" />No runs need attention</p>;
  return (
    <div className="home-attention">
      <header>
        <CircleAlert size={18} aria-hidden="true" />
        <h3>{attentionTitle(runs.length)}</h3>
        <HomeLink href="/workflows/instances?needsAttention=true">Review all<ArrowRight size={14} aria-hidden="true" /></HomeLink>
      </header>
      <ul className="home-rows home-rows--attention" aria-label="Runs that need attention">
        {runs.slice(0, attentionRows).map(run => <li key={run.id}>
          <HomeLink href={runHref(run)}>
            <strong title={runTitle(run)}>{runTitle(run)}</strong>
            {run.status === "Faulted" ? <StatusChip tone="danger">Faulted</StatusChip> : <StatusChip tone="warning">Retry needed</StatusChip>}
            <RunTime run={run} />
          </HomeLink>
        </li>)}
      </ul>
    </div>
  );
}

/** The server doesn't count the runs, so a full page only says how many there are at least. */
function attentionTitle(count: number) {
  if (count === 1) return "1 run needs attention";
  return `${count}${count >= homePageSize ? " or more" : ""} runs need attention`;
}

function RunTime({ run }: { run: HomeRunSummary }) {
  return <StudioTimestamp value={run.completedAt ?? run.startedAt ?? run.createdAt} format="short" invalidFallback="" />;
}

function runTitle(run: HomeRunSummary) {
  return run.name && run.name !== run.id ? run.name : "Workflow run";
}

function runHref(run: HomeRunSummary) {
  return `/workflows/instances/${encodeURIComponent(run.id)}`;
}
