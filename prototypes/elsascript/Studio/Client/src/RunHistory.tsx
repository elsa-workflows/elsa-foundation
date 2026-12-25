import React, { useEffect, useRef, useState } from "react";
import { AlertCircle, CheckCircle2, Clock3, RefreshCw, History, Code2 } from "lucide-react";
import { StudioButton as Button, StatusChip, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import type { Span } from "./scriptEditor";

type Event = { revision: number; step: {
  phase: string; name: string; detail?: string; sequence: number; at: { line: number; column: number }
}};
type Snapshot = { colors: Span[]; report: {
  definition: string; run: string; source: string; artifact: string; version: string; imports: string[];
  status: string; history: Event[]; observedAt: string; output?: {result?: unknown}; waiting: boolean;
  task?: { id: string; title: string; reference?: string; assigneeId: string }
}};

function timeline(events: Event[]) {
  // Retain distinct occurrences of the same call. A return shares the preceding sequence.
  const calls = new Map<string, Event>();
  const counts = new Map<string, number>();
  for (const event of events) {
    const key = event.step.phase === "returned" ? "return" : String(event.step.sequence);
    calls.set(key, event);
  }
  return [...calls.entries()].map(([key, event]) => {
    const { name, at, phase } = event.step;
    const id = name + "/" + at.line + "/" + at.column;
    const attempt = (counts.get(id) ?? 0) + 1;
    counts.set(id, attempt);
    const label = phase === "returned" ? "Return" : name === "delay" ? "Delay" : name;
    return { key, ...event, label, attempt };
  });
}

function Source({ snapshot, line, column }: { snapshot: Snapshot; line?: number; column?: number }) {
  const { colors, report } = snapshot;
  let start = 0;
  return <pre className="es-pinned es-script" aria-label="Read-only pinned source">{report.source.split("\n").map((raw, index) => {
    const text = raw.replace(/\r$/, "");
    const begin = start;
    start += raw.length + 1;
    let offset = 0;
    const parts: React.ReactNode[] = [];
    for (const span of colors) {
      if (span.to <= begin || span.from >= begin + text.length) continue;
      const from = Math.max(0, span.from - begin);
      const to = Math.min(text.length, span.to - begin);
      parts.push(text.slice(offset, from));
      parts.push(<span key={from} className={"es-token-" + span.kind}
        data-call={index + 1 === line && from + 1 === column || undefined}>{text.slice(from, to)}</span>);
      offset = to;
    }
    return <span key={index} data-line={index + 1} aria-current={index + 1 === line ? "location" : undefined}>
      <span aria-hidden="true">{index + 1}</span><code>{parts}{text.slice(offset)}</code>
    </span>;
  })}</pre>;
}

export function RunHistory({load, initialRun = "", back, decide}: {
  load: () => Promise<Snapshot[]>; initialRun?: string; back?: () => void;
  decide?: (run: string, task: string, approve: boolean) => Promise<void>;
}) {
  const [items, setItems] = useState<Snapshot[]>([]);
  const [run, select] = useState(initialRun);
  const [awaiting, waitForRun] = useState(!!initialRun);
  const [submitted, markSubmitted] = useState("");
  const [selection, choose] = useState("");
  const [error, fail] = useState("");
  const [busy, setBusy] = useState(true);
  const target = useRef<HTMLDivElement>(null);
  const selected = items.find(s => s.report.run === run) ?? (awaiting ? undefined : items[0]);
  const report = selected?.report;
  const rows = timeline(report?.history ?? []);
  const current = rows.find(row => row.key === selection) ?? rows.at(-1);
  const result = report?.output?.result;
  const status = report?.status === "Faulted" ? "Faulted" : report?.task ? "Awaiting approval" :
    report?.waiting ? "Waiting for timer" : typeof result === "string" ? result : report?.status;
  async function refresh() {
    setBusy(true);
    try {
      const result = await load();
      setItems(result);
      if (result.some(item => item.report.run === run)) waitForRun(false);
      else if (!awaiting) {
        select(result[0]?.report.run ?? "");
        choose("");
      }
      fail("");
    } catch (e) { fail((e as Error).message); }
    finally { setBusy(false); }
  }
  useEffect(() => { void refresh(); }, []);
  useEffect(() => {
    if (!back || busy || error || (!awaiting && (!report || (report.task && report.task.id !== submitted) || ["Faulted", "Finished", "Cancelled"].includes(report.status)))) return;
    const timer = setTimeout(() => void refresh(), 1200);
    return () => clearTimeout(timer);
  }, [back, busy, error, awaiting, report, submitted]);
  async function complete(approve: boolean) {
    if (!report?.task || !decide) return;
    setBusy(true);
    try {
      await decide(report.run, report.task.id, approve);
      markSubmitted(report.task.id);
      choose("");
      await refresh();
    } catch (e) { fail((e as Error).message); setBusy(false); }
  }
  function locate(key: string) {
    choose(key);
    requestAnimationFrame(() => target.current?.querySelector("[aria-current]")?.scrollIntoView({block: "center"}));
  }

  return <section className="es-workspace es-history" aria-label="ElsaScript execution history">
    <StudioShellBreadcrumbs items={[]} current="Execution history"/>
    <div className="es-bar es-actions">
      <div className="es-title"><h1>Execution history</h1>
        {report && <select aria-label="Workflow run" value={report.run}
          onChange={event => {select(event.target.value); choose("");}}>
          {items.map(({report: r}) => <option value={r.run} key={r.run}>{r.definition} · {r.task?.reference && r.task.reference + " · "}{r.run.slice(0,10)}</option>)}
        </select>}
      </div>
      <div className="es-row">
        {back && <Button onClick={back}>Back to editor</Button>}
        <Button disabled={busy} onClick={() => void refresh()}><RefreshCw size={14}/>Refresh</Button>
      </div>
    </div>
    {error && <div role="alert" className="es-problem">{error} {report && "Showing the last readable snapshot."}</div>}
    {!report && !error && <p role="status">{awaiting ? "Opening the published run…" : busy ? "Reading runs…" :
        back ? "No runs yet. Publish a saved workflow from the editor." : "No runs yet. Start an invoice in the local host, then refresh."}</p>}
    {report && <>
      <div className="es-bar es-result">
        <div className="es-row">
          <StatusChip tone={report.status === "Faulted" ? "danger" : report.status === "Finished" ? "neutral" : "warning"}>{status}</StatusChip>
          {report.task && <span>{report.task.title}{report.task.reference && <strong> · {report.task.reference}</strong>} · Assigned to {report.task.assigneeId}</span>}
          {report.task && report.task.id === submitted && <span>Decision submitted</span>}
          {report.task && decide && report.task.id !== submitted && <>
            <Button disabled={busy} onClick={() => void complete(false)}>Reject</Button>
            <Button variant="primary" disabled={busy} onClick={() => void complete(true)}>Approve</Button>
          </>}
          {report.waiting && <span>The local host resumes execution when the timer is due.</span>}
          {result !== undefined && typeof result !== "string" && <code aria-label="Workflow result">{JSON.stringify(result)}</code>}
          <small>{back ? "Updated" : "Snapshot"} · {new Date(report.observedAt).toLocaleString()}</small>
        </div>
        <details><summary>Run details</summary>
          <div>Run · {report.run}</div><div>Artifact · {report.artifact}</div>
          {report.imports.map(item => <div key={item}>{item}</div>)}
        </details>
      </div>
      <div className="es-panes">
        <section className="es-pane">
          <div className="es-bar"><h2><History size={16}/>Steps</h2><small>Select a step to locate its source</small></div>
          {rows.map(({step, key, revision, label, attempt}) => {
            const failed = step.phase === "failed";
            const pending = step.phase === "scheduled";
            const Icon = failed ? AlertCircle : pending ? Clock3 : CheckCircle2;
            const detail = pending ? "Waiting" : step.phase === "returned" ? status : step.detail === "Done" ? "Completed" : step.detail;
            return <button key={key} type="button" className="es-history-step" aria-pressed={key === current?.key}
              data-phase={step.phase} onClick={() => locate(key)}>
              <Icon size={17} aria-hidden="true"/>
              <span><strong>{label}{(attempt > 1 || failed) && " · Attempt " + attempt}</strong>
                <small>{failed && "Failed · "}{detail}</small></span>
              <small>Line {step.at.line}<br/>Rev {revision}</small>
            </button>;
          })}
          {!rows.length && <small>No script steps were recorded.</small>}
        </section>
        <section className="es-pane" ref={target}>
          <div className="es-bar"><h2><Code2 size={16}/>Pinned source</h2>
            <small>v{report.version} · {report.artifact.slice(0,10)} · Read-only</small></div>
          <Source snapshot={selected} line={current?.step.at.line} column={current?.step.at.column}/>
        </section>
      </div>
    </>}
  </section>;
}
