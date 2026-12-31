import React, { useEffect, useRef, useState } from "react";
import { AlertCircle, CheckCircle2, Clock3, CircleStop, RefreshCw, History, Code2 } from "lucide-react";
import { StudioButton as Button, CopyableIdentifier, StudioShellBreadcrumbs, StudioTimestamp } from "@elsa-workflows/studio-ui";
import { WorkflowStatusBadge } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/shared/WorkflowStatusBadge";
import { ScriptCanvas, type RunMark } from "./ScriptCanvas";
import { RunList, runStatus } from "./RunList";
import type { Step } from "./module";
import type { Span } from "./scriptEditor";

type Event = { revision: number; step: {
  target?: string; version?: string; childRun?: string;
  reference?: string; frame?: string; path?: string[]; parent?: string; label?: string; causes?: string[];
  phase: string; name: string; detail?: string; sequence: number; at: { line: number; column: number }
}};
type Review = { id: string; title: string; reference?: string; assigneeId: string };
export type Snapshot = { colors: Span[]; report: {
  parent?: string; origin?: string; definition: string; run: string; source: string; artifact: string; version: string; imports: string[];
  status: string; history: Event[]; startedAt?: string; observedAt: string; output?: {result?: unknown}; waiting: boolean;
  task?: Review; tasks?: Review[]
}};

function timeline(events: Event[]) {
  // Step numbers are scoped to one activation, including each iteration of a parallel loop.
  const calls = new Map<string, Event>();
  const children = new Map<string, string[]>();
  const counts = new Map<string, number>();
  for (const {revision, step} of events) {
    const frame = step.frame ?? "root";
    const call = frame + "/" + step.sequence;
    const returned = step.phase === "returned";
    const fault = step.phase === "faulted";
    // A branch's implicit return adds no information after its last step. Keep pure branches.
    if (returned && step.parent && (step.sequence || !step.path?.length)) continue;
    if (fault && calls.get(call)?.step.phase === "failed") continue;
    const key = returned || fault ? frame + "/" + step.phase : call;
    const previous = calls.get(key);
    if (!previous) {
      const parent = step.parent ?? "";
      if (!children.has(parent)) children.set(parent, []);
      children.get(parent)!.push(key);
    }
    calls.set(key, {revision, step: {...step, label: step.label ?? previous?.step.label}});
  }
  const rows = [];
  const pending = [...(children.get("") ?? [])].reverse();
  while (pending.length) {
    const key = pending.pop()!;
    const event = calls.get(key)!;
    const { name, at, phase, label, parent, path, frame } = event.step;
    const group = parent ? calls.get(parent)?.step.name : null;
    const branch = group === "parallel" || group === "parallel for" ? path?.at(-1) : undefined;
    if (phase === "returned" && parent && !branch) continue;
    const id = [frame, name, at.line, at.column].join("/");
    const attempt = (counts.get(id) ?? 0) + 1;
    counts.set(id, attempt);
    const title = phase === "returned" ? "Return" : name === "delay" ? "Delay" : name || "Expression";
    const nested = children.get(key) ?? [];
    rows.push({ key, ...event, branch, title, label: [branch, title, event.step.version && "v" + event.step.version, event.step.childRun?.slice(0,8), label].filter(Boolean).join(" · "),
      attempt, depth: path?.length ?? 0, composite: nested.length > 0 });
    for (let i = nested.length - 1; i >= 0; i--) pending.push(nested[i]);
  }
  return rows;
}

type Row = ReturnType<typeof timeline>[number];

function describe(row: Row, terminal: boolean) {
  const {step, composite} = row;
  if (step.phase === "failed" || step.phase === "faulted") return "Faulted";
  if (step.phase === "scheduled") return terminal ? "Stopped" : composite ? "Running" : "Waiting";
  return "Completed";
}

// One node per recorded occurrence. Repeated attempts keep their own evidence.
// Parent links describe containment, never an inferred order between parallel branches.
function RunDiagram({rows, current, terminal, locate}: {
  rows: Row[]; current?: Row; terminal: boolean; locate(key:string):void
}) {
  const marks = new Map<Step, RunMark>();
  const nodes = new Map<string, Step>();
  for (const row of rows) {
    const parallel = row.step.name === "parallel" || row.step.name === "parallel for";
    const title = row.branch ? row.title : row.label;
    const node: Step = { label: title + (row.attempt > 1 ? " · Attempt " + row.attempt : ""),
      kind: parallel ? "parallel" : row.composite ? "group" : row.step.phase === "returned" ? "step" : "call",
      children: [], ...row.step.at };
    nodes.set(row.key, node);
    marks.set(node, {status: describe(row, terminal), select: () => locate(row.key)});
  }
  const roots: Step[] = [];
  for (const row of rows) {
    const parent = row.step.parent && nodes.get(row.step.parent);
    const node = nodes.get(row.key)!;
    if (parent && parent.kind === "parallel") {
      const label = row.branch ?? row.step.frame ?? row.key;
      let lane = parent.children.find(child => child.label === label);
      if (!lane) {
        lane = {kind:"branch", label, children:[]};
        parent.children.push(lane);
      }
      lane.children.push(node);
    } else (parent ? parent.children : roots).push(node);
  }
  return <ScriptCanvas trees={roots} marks={marks} valid mapping={{
    selected:current && nodes.get(current.key), starts:[], running:[]
  }}/>;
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

export function RunHistory({load, initialRun = "", back, decide, cancel, draft}: {
  draft?: boolean; load: () => Promise<Snapshot[]>; initialRun?: string; back?: () => void;
  cancel?: (run: string) => Promise<void>;
  decide?: (run: string, task: string, approve: boolean) => Promise<void>;
}) {
  const [items, setItems] = useState<Snapshot[]>([]);
  const [listing, showList] = useState(!initialRun && !!back);
  const [filter, changeFilter] = useState({query:"",status:""});
  const [run, select] = useState(initialRun);
  const [awaiting, waitForRun] = useState(!!initialRun);
  const [taskId, selectTask] = useState("");
  const confirm = useRef<HTMLDialogElement>(null);
  const [submitted, markSubmitted] = useState("");
  const [selection, choose] = useState("");
  const [error, fail] = useState("");
  const [busy, setBusy] = useState(true);
  const target = useRef<HTMLDivElement>(null);
  const selected = items.find(s => s.report.run === run) ?? (awaiting ? undefined : items[0]);
  const report = selected?.report;
  const parent = items.find(s => s.report.run === report?.parent)?.report;
  const children = report ? items.filter(s => s.report.parent === report.run) : [];
  function navigate(id: string) {
    showList(false);
    select(id);
    choose("");
    selectTask("");
    requestAnimationFrame(() => target.current?.closest(".es-history")?.scrollTo(0,0));
  }
  const tasks = report?.tasks ?? (report?.task ? [report.task] : []);
  const task = tasks.find(t => t.id === taskId) ?? tasks[0];
  const rows = timeline(report?.history ?? []);
  const current = rows.find(row => row.key === selection) ?? rows.at(-1);
  const result = report?.output?.result;
  const terminal = !!report && ["Cancelled", "Faulted"].includes(report.status);
  const title = draft ? "Draft execution history" : "Execution history";
  const status = report && runStatus(report);
  const requestId = useRef(0);
  async function refresh(background = false) {
    const id = ++requestId.current;
    if (!background) setBusy(true);
    try {
      const result = await load();
      if (id !== requestId.current) return;
      setItems(result);
      if (result.some(item => item.report.run === run)) waitForRun(false);
      else if (!awaiting) {
        select(result[0]?.report.run ?? "");
        choose("");
      }
      fail("");
    } catch (e) { if (id === requestId.current) fail((e as Error).message); }
    finally { if (id === requestId.current) setBusy(false); }
  }
  useEffect(() => { void refresh(); }, []);
  useEffect(() => {
    if (listing || !back || busy || error || (!awaiting && (!report || ["Faulted", "Finished", "Cancelled"].includes(report.status)))) return;
    // A newly admitted run may still be missing from several snapshots. Re-arm on each response.
    const timer = setTimeout(() => void refresh(true), 1200);
    return () => clearTimeout(timer);
  }, [listing, back, busy, error, awaiting, report, items]);
  async function complete(approve: boolean) {
    if (!report || !task || !decide) return;
    requestId.current++;
    setBusy(true);
    try {
      await decide(report.run, task.id, approve);
      markSubmitted(task.id);
      choose("");
      await refresh();
    } catch (e) { fail((e as Error).message); setBusy(false); }
  }
  async function cancelRun() {
    if (!report || !cancel) return;
    confirm.current?.close();
    requestId.current++;
    setBusy(true);
    try {
      await cancel(report.run);
      await refresh();
    } catch (e) { fail((e as Error).message); setBusy(false); }
  }
  function locate(key: string) {
    choose(key);
    requestAnimationFrame(() => {
      target.current?.querySelector("[aria-current]")?.scrollIntoView({block:"nearest"});
      target.current?.closest(".es-history")?.querySelector(".es-history-step[aria-pressed=true]")?.scrollIntoView({block:"nearest"});
    });
  }

  if (back && listing) return <RunList items={items} draft={draft} busy={busy} error={error} filter={filter}
    change={changeFilter} back={back} open={navigate} refresh={() => refresh()}/>;

  return <section className="es-workspace es-history" aria-label="ElsaScript execution history">
    <StudioShellBreadcrumbs items={[]} current={title}/>
    <div className="es-bar es-actions">
      <div className="es-title"><h1>{title}</h1>
        {report && <select aria-label="Workflow run" value={report.run} disabled={busy}
          onChange={event => navigate(event.target.value)}>
          {items.map(({report: r}) => <option value={r.run} key={r.run}>
            {[r.definition, r.history[0]?.step.reference ?? r.task?.reference, r.run.slice(0,10)].filter(Boolean).join(" · ")}
          </option>)}
        </select>}
      </div>
      <div className="es-row">
        {cancel && report?.status === "Running" && <Button disabled={busy} onClick={() => confirm.current?.showModal()}>Cancel run</Button>}
        {back && <Button onClick={()=>{ showList(true); void refresh(); }}>{draft ? "Draft runs" : "All runs"}</Button>}
        {back && <Button onClick={back}>Back to editor</Button>}
        <Button disabled={busy} onClick={() => void refresh()}><RefreshCw size={14}/>Refresh</Button>
      </div>
    </div>
    {error && <div role="alert" className="es-problem">{error} {report && "Showing the last readable snapshot."}</div>}
    {!report && !error && <p role="status">{awaiting ? "Opening the run…" : busy ? "Reading runs…" :
        draft ? "No draft runs yet. Run a draft from the editor." : back ? "No runs yet. Publish a saved workflow from the editor." : "No runs yet. Start an invoice in the local host, then refresh."}</p>}
    {report && <>
      {cancel && <dialog ref={confirm} aria-labelledby="cancel-heading">
        <h2 id="cancel-heading">Cancel this run?</h2>
        <p>Stop all pending branches of {report.definition} · {report.run.slice(0,10)}. Completed work will remain.</p>
        <div className="es-row">
          <Button onClick={() => confirm.current?.close()}>Keep running</Button>
          <Button disabled={busy} onClick={() => void cancelRun()}>Confirm cancellation</Button>
        </div>
      </dialog>}
      <div className="es-bar es-result">
        <div className="es-row">
          <WorkflowStatusBadge status={status!}/>
          {tasks.length > 1 && <select aria-label="Review task" disabled={busy} value={task.id} onChange={event => selectTask(event.target.value)}>
            {tasks.map(t => <option key={t.id} value={t.id}>{t.title} · {t.id.slice(0,8)}</option>)}
          </select>}
          {task && <span>{task.title}{task.reference && <strong> · {task.reference}</strong>} · Assigned to {task.assigneeId}</span>}
          {task && task.id === submitted && <span>Decision submitted</span>}
          {task && decide && task.id !== submitted && <>
            <Button disabled={busy} onClick={() => void complete(false)}>Reject</Button>
            <Button variant="primary" disabled={busy} onClick={() => void complete(true)}>Approve</Button>
          </>}
          {report.waiting && <span>The local host resumes execution when the timer is due.</span>}
          {result !== undefined && <code aria-label="Workflow result">
            {JSON.stringify(result).split(/(?<=,)/).map((part, i) => <React.Fragment key={i}>{part}<wbr/></React.Fragment>)}
          </code>}
          <small>{back ? "Updated" : "Snapshot"} · <StudioTimestamp value={report.observedAt}/></small>
        </div>
        {(parent || children.length > 0) && <nav aria-label="Related runs" className="es-row es-relations">
          {parent && <Button disabled={busy} onClick={() => navigate(parent.run)}>Back to parent · {parent.definition}</Button>}
          {children.map(({report: r}) => <Button key={r.run} disabled={busy} onClick={() => navigate(r.run)}>
            Open child · {r.definition} · v{r.version} · {r.status} · {r.run.slice(0,8)}
          </Button>)}
        </nav>}
        <details><summary>Run details</summary>
          <div><CopyableIdentifier label="Run ID" value={report.run}/></div><div><CopyableIdentifier label="Artifact" value={report.artifact}/></div>
          {report.imports.map(item => <div key={item}>{item}</div>)}
        </details>
      </div>
      <div className="es-panes es-run-workbench">
        <section className="es-pane">
          <div className="es-bar"><h2><History size={16}/>Timeline</h2><small>{rows.length} steps</small></div>
          {rows.map(({step, key, revision, label, attempt, depth, composite}) => {
            const failed = step.phase === "failed" || step.phase === "faulted";
            const pending = step.phase === "scheduled";
            const stopped = pending && terminal;
            const Icon = stopped ? CircleStop : failed ? AlertCircle : pending ? Clock3 : CheckCircle2;
            const detail = stopped ? report.status === "Cancelled" ? "Cancelled" : "Stopped" :
              pending ? composite ? "Running" : "Waiting" :
              step.phase === "returned" ? step.parent ? "Completed" : status :
              step.detail === "Done" ? "Completed" : step.detail;
            return <button key={key} type="button" className="es-history-step" aria-pressed={key === current?.key}
              style={{"--depth": Math.min(depth, 5)} as React.CSSProperties}
              data-phase={stopped ? "stopped" : failed ? "failed" : step.phase} onClick={() => locate(key)}>
              <Icon size={17} aria-hidden="true"/>
              <span><strong>{label}{(attempt > 1 || (failed && !depth && !composite)) && " · Attempt " + attempt}</strong>
                <small>{failed && "Failed · "}{detail}{!!step.causes?.length && " · " + step.causes.join(", ")}</small></span>
              <small>Line {step.at.line}<br/>Rev {revision}</small>
            </button>;
          })}
          {!rows.length && <small>{report.origin === "External workflow" ? "This child runs outside ElsaScript." : "No script steps were recorded."}</small>}
        </section>
        {rows.length > 0 && <section className="es-pane es-run-diagram" aria-label="Workflow run canvas">
          <div className="es-bar"><h2>Diagram</h2><small>Read-only</small></div>
          <RunDiagram key={report.run} rows={rows} current={current} terminal={terminal} locate={locate}/>
        </section>}
        <section className="es-pane" ref={target}>
          <div className="es-bar"><h2><Code2 size={16}/>Pinned source</h2>
            <small>v{report.version} · {report.artifact.slice(0,10)} · Read-only</small></div>
          {current && <div className="es-row es-inspection">
            <strong>{current.label}</strong><WorkflowStatusBadge status={describe(current, terminal)}/>
            <small>Line {current.step.at.line} · Revision {current.revision}</small>
          </div>}
          {report.source ? <Source snapshot={selected} line={current?.step.at.line} column={current?.step.at.column}/> :
            <small>This published workflow has no ElsaScript source. See Run details for the exact artifact.</small>}
        </section>
      </div>
    </>}
  </section>;
}
