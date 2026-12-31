import React, { useEffect, useRef, useState } from "react";
import { Braces, Code2, FilePlus2, GitFork, Play, RotateCcw, Save, Undo2 } from "lucide-react";
import { StudioButton as Button, StatusChip, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import { StudioCodeEditor, jsonLanguageAdapter, plainTextLanguageAdapter } from "@elsa-workflows/studio-code-editor";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { ScriptLink, scriptAdapter, type Span, type Active, type Navigation } from "./scriptEditor";
import { ScriptCanvas } from "./ScriptCanvas";
import { RunHistory } from "./RunHistory";
import { Publications, changedPins, type Contract, type Proposal, type Publication } from "./Publications";
import "./styles.css";

export function register(api: ElsaStudioModuleApi) {
  const page = { id: "elsascript", label: "ElsaScript", path: "/elsascript" };
  api.navigation.add({ ...page, order: 12, placement: "build", icon: Braces });
  api.routes.add({ ...page, component: Workspace });
}

type Mount = { singleFile?: string; hosted?: boolean; inspection?: boolean; files: string[]; location: string; writable: boolean;
  package?: { workflows: { id: string; file: string; entry: string; version: string }[] } };
type FileState = { name: string; revision: string | null; source: string; writable: boolean };
type Edit = { start: number; literal: string };
export type Step = { label: string; kind: string; children: Step[]; line?: number; column?: number; from?: number; to?: number; timeout?: Edit };
type Preview = Proposal & { activities?: Record<string,Step>; diagram?: Step; diagrams?: {name:string; line:number; tree:Step}[]; colors?: Span[]; problem?: Issue; entry?: string; entries?: string[]; id?: string; version?: string; inputs?: unknown };
type Run = { wait?: {id:string; key:string; stamp?:string; description?:string}; virtualMilliseconds?: number; file:string; active: Active[]; registered?:string[]; fault?: string; runId: string; status: string; entry: string; output?: unknown; task?: string; owner?: string; revision: string;
  report?: { candidate: string; checks: {platform: string; passed: boolean}[]; review: {blockers: unknown[]} } };
type Issue = { message: string; line?: number; range?: Span };
const idle: Active[] = [];
const csAdapter = { ...plainTextLanguageAdapter, displayName: "C#" };

async function request<T>(route: string, value?: unknown): Promise<T> {
  const response = await fetch("/innovation/" + route, {
    method: value ? "POST" : "GET",
    headers: { "X-ElsaScript": "1", "Content-Type": "application/json" },
    body: value ? JSON.stringify(value) : undefined
  });
  const result = await response.json();
  if (!response.ok) throw Object.assign(new Error(result.error ?? "Could not read the workspace."), { line: result.line, status: response.status });
  return result;
}

async function execute(body: object, progress: (run: Run) => void) {
  const response = await fetch("/innovation/run", {
    method:"POST", headers:{"X-ElsaScript":"1","Content-Type":"application/json"}, body:JSON.stringify(body)
  });
  if (!response.ok) throw new Error((await response.json()).error ?? "Unable to start run.");
  const reader = response.body!.pipeThrough(new TextDecoderStream()).getReader();
  let buffer = "";
  try {
    for (;;) {
      const {value,done} = await reader.read();
      if (done) throw new Error("Run interrupted. Reload to check for a pending decision.");
      const rows = (buffer + value).split("\n");
      buffer = rows.pop()!;
      for (const row of rows) {
        const item = JSON.parse(row);
        if (item.error) throw new Error(item.error);
        if (item.result) { progress(item.result); return; }
        progress(item);
      }
    }
  } finally { reader.releaseLock(); }
}

export type Mapping = {
  update?: (edit: Edit, value: string) => void; jump?: (offset: number) => void;
  selected?: Step; running: Active[]; starts:number[];
};
function selectedNode(nodes: Step[], pos: number, line: number, column: number): Step | undefined {
  let nearest: Step | undefined;
  let match: Step | undefined;
  function walk(node: Step) {
    if (node.line === line && node.label && (!nearest || (node.column ?? 1) <= column &&
        (node.column ?? 1) >= (nearest.column ?? 1))) nearest = node;
    if (node.from != null && node.to != null && pos >= node.from && pos <= node.to) match = node;
    node.children.forEach(walk);
  }
  nodes.forEach(walk);
  return match ?? nearest;
}
function Tree({ node, mapping }: { node: Step; mapping: Mapping }) {
  const {update, jump, selected, running, starts} = mapping;
  const offset = node.from ?? (node.line ? starts[node.line-1] + (node.column ?? 1) - 1 : undefined);
  const live = node.from != null && running.some(a => a.name === node.label && starts[a.line-1]+a.column-1 === node.from);
  const split = ["parallel", "decision"].includes(node.kind);
  const before = node.kind === "decision" ? node.children.filter(c => c.kind !== "branch") : [];
  const children = node.kind === "decision" ? node.children.filter(c => c.kind === "branch") : node.children;
  const edit = node.timeout;
  return <div className={"es-node es-" + node.kind} data-selected={selected === node || undefined} data-live={live || undefined}>
    {node.label && <div className="es-label">
      {jump && offset != null ? <button className="es-jump" title={"Go to line " + node.line} onClick={() => jump(offset)}>{node.label}</button> :
        <span>{node.label}</span>}
      {live && <strong className="es-live">Active</strong>}
      {node.line && <small>L{node.line}</small>}
    </div>}
    {edit && <label className="es-time">Reassign after
      {update ? <select aria-label="Reassign after" value={edit.literal}
        onChange={event => update(edit, event.target.value)}>
        {[...new Set(["8h", "12h", "24h", "48h", edit.literal])].map(v => <option key={v}>{v}</option>)}
      </select> : <strong>{edit.literal}</strong>}
    </label>}
    {before.length > 0 && <div className="es-sequence">{before.map((child,i) =>
      <Tree key={i} node={child} mapping={mapping}/>)}</div>}
    {children.length > 0 && <div className={split ? "es-lanes" : "es-sequence"}>
      {children.map((child, i) => <Tree key={i} node={child} mapping={mapping} />)}
    </div>}
    {node.kind === "parallel" && <div className="es-join">Wait for all</div>}
    {node.kind === "branch" && node.children.length === 0 && <small>Next step</small>}
  </div>;
}

function Workspace() {
  const [library, setLibrary] = useState<Publication[]>([]);
  const [review, setReview] = useState<{id:string; start:boolean}>();
  const [draftHistory, setDraftHistory] = useState(false);
  const [identity, setIdentity] = useState<string>();
  const [published, setPublished] = useState("");
  const [history, showHistory] = useState<string>();
  const [mount, setMount] = useState<Mount>();
  const [file, setFile] = useState<FileState>();
  const [text, setText] = useState("");
  const [entry, setEntry] = useState<string>();
  const [preview, setPreview] = useState<Preview>();
  const [problem, setProblem] = useState<Issue>();
  const [stale, setStale] = useState("");
  const [conflict, setConflict] = useState(false);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [creating, setCreating] = useState(false);
  const [undo, setUndo] = useState<string[]>([]);
  const [run, setRun] = useState<Run>();
  const [canvasPreference, setCanvas] = useState<boolean>();
  const [payload, setPayload] = useState("true");
  const [inputs, setInputs] = useState("");
  const dialog = useRef<HTMLDialogElement>(null);
  const newButton = useRef<HTMLButtonElement>(null);
  const dirty = file && (file.revision == null || text !== file.source);
  const editable = file?.writable && !busy;
  const isScript = file?.name.endsWith(".elsa");
  const canvas = canvasPreference ?? Boolean(isScript);
  const released = mount?.package?.workflows.filter(w => w.file === file?.name);
  const current = released?.find(w => w.entry === preview?.entry);
  const nav = useRef<Navigation | null>(null);
  const map = useRef<HTMLDivElement>(null);
  const [cursor, setCursor] = useState(-1);
  const [colors, setColors] = useState<Span[]>();
  const [checked, setChecked] = useState<string>();
  const valid = !!preview && !stale && !problem && checked === text;
  const active = library.find(p=>p.contract.id===identity);
  const upgrade = active && valid && changedPins(active,preview);
  const fresh = valid && !dirty && file && run?.file === file.name && run.revision === file.revision;
  const running = fresh ? run?.active ?? idle : idle;
  const starts = React.useMemo(() => [0, ...Array.from(text.matchAll(/\n/g), m => m.index! + 1)], [text]);
  const trees = preview?.diagrams?.map(d => d.tree) ?? (preview?.diagram ? [preview.diagram] : []);
  const cursorLine = starts.filter(n => n <= cursor).length;
  const outline = [...trees, ...Object.values(preview?.activities ?? {})];
  const selected = valid && isScript && cursorLine ? selectedNode(outline, cursor, cursorLine, cursor - starts[cursorLine-1] + 1) : undefined;
  useEffect(() => {
    const pane = map.current;
    const target = running.length ? Array.from(pane?.querySelectorAll("[data-live] > .es-label") ?? []).at(-1)
      : pane?.querySelector("[data-selected] > .es-label");
    if (!pane || !target) return;
    const bounds = pane.getBoundingClientRect(), row = target.getBoundingClientRect();
    if (row.top < bounds.top || row.bottom > Math.min(bounds.bottom, window.innerHeight - 24))
      pane.scrollTop += row.top - bounds.top - pane.clientHeight / 3;
  }, [selected, running]);

  function display(next: FileState, selected?: string) {
    setIdentity(undefined); setStale(""); setPublished(""); setColors([]); setCursor(-1); setChecked(undefined);
    setConflict(false); setFile(next); setText(next.source); setEntry(selected); setPreview(undefined);
    setProblem(undefined); setUndo([]); setRun(prev => prev?.task || prev?.wait ? prev : undefined); setInputs("");
  }
  async function perform(task: () => Promise<void>) {
    setError(""); setBusy(true);
    try { await task(); }
    catch (e) {
      const status = (e as {status?: number}).status;
      if (status === 412) {
        setPublished(""); setStale((e as Error).message);
      } else if (status === 409) {
        setConflict(true);
        setError(dirty ? (e as Error).message : "The file changed on disk. Reload it to review the changes before publishing.");
      } else setError((e as Error).message);
    } finally { setBusy(false); }
  }
  function mayLeave() { return !dirty || window.confirm("Discard your unsaved edits?"); }
  function cancelCreate() {
    dialog.current?.close();
    setCreating(false);
    setError("");
    requestAnimationFrame(() => newButton.current?.focus());
  }
  async function open(name?: string) {
    const list = await request<Mount>("files");
    if (list.inspection) { setMount(list); return; }
    if (list.hosted) setLibrary(await request<Publication[]>("publications"));
    const selected = name ?? list.files.find(f => f.endsWith(".elsa")) ?? list.files[0];
    if (!selected) { setMount(list); setFile(undefined); return; }
    const [next, pending] = await Promise.all([
      request<FileState>("file?name=" + encodeURIComponent(selected)), list.hosted ? {run: undefined} : request<{run?: Run}>("pending")
    ]);
    setMount(list);
    display(next, list.package?.workflows.find(w => w.file === selected)?.entry);
    setRun(pending.run);
  }
  useEffect(() => { void perform(() => open()); }, []);
  useEffect(() => {
    if (!dirty) return;
    function warn(e: BeforeUnloadEvent) { e.preventDefault(); e.returnValue = true; }
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [dirty]);
  useEffect(() => {
    if (!file) return;
    let active = true;
    const timer = setTimeout(() => {
      request<Preview>("preview", { name: file.name, source: text, entry })
        .then(result => {
          if (!active) return;
          setIdentity(result.id); setStale(""); setColors(result.colors ?? []); setProblem(result.problem); setChecked(text);
          if (!result.problem) setPreview(result);
        })
        .catch(e => { if (active) { setProblem(e); setChecked(undefined); } });
    }, 140);
    return () => { active = false; clearTimeout(timer); };
  }, [file, text, entry]);
  useEffect(() => {
    if (creating) dialog.current?.showModal();
  }, [creating]);

  function change(value: string) {
    if (value === text) return;
    setColors(undefined); setChecked(undefined); setProblem(undefined); setText(value); setRun(prev => prev?.task || prev?.wait ? prev : undefined);
  }
  function patch(edit: Edit, value: string) {
    if (!editable || text.slice(edit.start, edit.start + edit.literal.length) !== edit.literal) return;
    setUndo([...undo, text]);
    change(text.slice(0, edit.start) + value + text.slice(edit.start + edit.literal.length));
  }
  function format() {
    if (!valid || !editable) return;
    void perform(async () => {
      const result = await request<{source:string}>("format", {source:text});
      if (result.source !== text) { setUndo([...undo, text]); change(result.source); }
    });
  }
  async function save() {
    if (!file || conflict) return;
    const saved = await request<FileState>("save", { name: file.name, revision: file.revision, source: text });
    setFile(saved);
    setMount(await request<Mount>("files"));
  }
  async function publish() {
    if (!file || !preview) return;
    const result = await request<{id:string; artifactId:string; version:string}>("publish", {
      name: file.name, revision: file.revision, entry: preview.entry, artifact: preview.artifact, published: active?.contract.artifactId
    });
    setPublished(result.artifactId);
    setLibrary(await request<Publication[]>("publications"));
  }
  async function start() {
    if (!file || !preview) return;
    const values = inputs.trim() ? JSON.parse(inputs) : preview.inputs;
    if (!values || typeof values !== "object" || Array.isArray(values)) throw new Error("Inputs must be a JSON object.");
    if (mount?.hosted) {
      const result = await request<{run: string}>("publish-run", {
        name: file.name, revision: file.revision, entry: preview.entry, artifact: preview.artifact, inputs: values, published: active?.contract.artifactId
      });
      setLibrary(await request<Publication[]>("publications"));
      viewRun(result.run);
      return;
    }
    try { await execute({name:file.name, revision:file.revision, entry:preview.entry, inputs:values}, setRun); }
    catch (e) { setRun((await request<{run?: Run}>("pending")).run); throw e; }
  }
  async function create(form: FormData) {
    const id = String(form.get("id")).trim();
    const name = id + ".elsa";
    if (mount?.files.includes(name)) throw new Error("That filename already exists.");
    const body = form.get("template") === "release" ? (await request<{ source: string }>("template")).source :
      'workflow Greeting(): String {\n    return "Hello, Elsa!"\n}\n';
    display({ name, revision: null, writable: true, source: '@id("' + id + '")\n' + body });
    dialog.current?.close(); setCreating(false);
  }
  function viewRun(run:string, draft = false) {
    setPublished(""); setDraftHistory(draft); showHistory(run);
  }
  function publishSelection(andRun:boolean) {
    if (upgrade) setReview({id:active.contract.id, start:andRun});
    else void perform(andRun ? start : publish);
  }
  function inputText() { return inputs || JSON.stringify(preview?.inputs ?? {}, null, 2); }
  async function draft() {
    if (!valid) return;
    const result = await request<{run:string}>("draft", { name:file?.name, source:text, entry:preview.entry, artifact:preview.artifact,
      inputs:JSON.parse(inputText()) });
    viewRun(result.run,true);
  }
  function launch(contract:Contract, json:string) {
    setReview(undefined);
    void perform(async () => {
      const result = await request<{run:string}>("launch", { id:contract.id, artifact:contract.artifactId, inputs:JSON.parse(json) });
      viewRun(result.run);
    });
  }
  const route = draftHistory ? "drafts/" : "";
  if (mount?.inspection) return <RunHistory load={() => request("history")} />;
  return <>
    {mount?.hosted && history !== undefined && <RunHistory draft={draftHistory} load={() => request(route+"history")} initialRun={history}
      back={() => showHistory(undefined)} cancel={run => request(route+"cancel", {run})}
      decide={(run, task, approve) => request(route+"task", {run, task, approve})}/>}
    <section hidden={history !== undefined} className="es-workspace" aria-label="ElsaScript workspace">
    {history === undefined && <StudioShellBreadcrumbs items={[]} current={file?.name ?? "ElsaScript"} />}
    <div className="es-bar">
      <div className="es-title"><h1>ElsaScript</h1><small>{mount?.hosted && "Elsa host · "}{mount?.location}</small></div>
      <div className="es-row">
      {mount?.hosted && <>
        <Button disabled={busy} onClick={() => void perform(async () => {
          setLibrary(await request<Publication[]>("publications")); setReview({id:"",start:false});
        })}>Publications</Button>
        <Button disabled={busy} onClick={() => viewRun("", true)}>Draft runs</Button>
        <Button disabled={busy} onClick={() => viewRun("")}>Runs</Button>
      </>}
      {mount?.writable && !mount.singleFile && <Button ref={newButton} disabled={busy} onClick={() => {
        if (mayLeave()) { setError(""); setCreating(true); }
      }}><FilePlus2 size={16}/>New script</Button>}
      </div>
    </div>
    {review && <Publications items={library} initial={review.id} proposal={valid && review.id ? preview : undefined}
      source={text} inputs={inputText()} close={()=>setReview(undefined)} launch={launch} startAfter={review.start}
      issue={problem?.message} apply={dirty || conflict || !valid ? undefined : andRun=>{
        setReview(undefined); void perform(andRun ? start : publish);
      }}/>}
    {creating && <dialog ref={dialog} aria-label="New ElsaScript workflow"
      onCancel={e => { e.preventDefault(); cancelCreate(); }}>
      <form onSubmit={event => {
        event.preventDefault();
        const data = new FormData(event.currentTarget);
        void perform(() => create(data));
      }}>
        <h2>New script</h2>
        <label>Workflow ID<input autoFocus name="id" required pattern="[a-zA-Z0-9][a-zA-Z0-9._\-]*" maxLength={100}
          placeholder="team.release" /></label>
        <label>Start with<select name="template">{!mount?.hosted && <option value="release">Release with parallel checks</option>}
          <option value="greeting">Simple greeting</option></select></label>
        {error && <div role="alert">{error}</div>}
        <div className="es-row"><Button onClick={cancelCreate}>Cancel</Button>
          <Button type="submit" disabled={busy} variant="primary">Create draft</Button></div>
      </form>
    </dialog>}
    {stale && !creating && <div className="es-warning es-row" role="alert">{stale}
      {file && <Button disabled={busy} size="sm" onClick={()=>void perform(async ()=>{
        setLibrary(await request<Publication[]>("publications"));
        setChecked(undefined);
        // Re-run the preview effect without reloading the document or resetting edits and inputs.
        setFile({...file});
      })}>Refresh preview</Button>}
    </div>}
    {error && !creating && <div className="es-warning" role="alert">{error}</div>}
    {file && mount ? <>
      <div className="es-bar es-actions">
        <div className="es-row">
          <select aria-label="Workflow file" value={file.name} disabled={busy} onChange={event => {
            const name = event.target.value;
            if (mayLeave()) void perform(() => open(name));
          }}>
            {[...new Set([file.name, ...mount.files])].map(name => <option key={name}>{name}</option>)}
          </select>
          <StatusChip tone={conflict || dirty ? "warning" : "neutral"}>{conflict ? "Changed on disk" : dirty ? "Unsaved" : file.writable ? "Saved" : "Read-only"}</StatusChip>
        </div>
        <div className="es-row">
          <Button disabled={busy} onClick={() => { if (mayLeave()) void perform(() => open(file.revision ? file.name : undefined)); }}>
            <RotateCcw size={14}/>{file.revision ? "Reload" : "Discard"}</Button>
          {file.writable && <Button disabled={!dirty || busy || conflict} onClick={() => void perform(save)}><Save size={14}/>Save</Button>}
          {preview?.entries && preview.entries.length > 1 && <label className="es-row">Run entry
            <select aria-label="Entry point" value={preview.entry} disabled={busy || !valid}
              onChange={e => { setEntry(e.target.value); setChecked(undefined); setRun(prev => prev?.task || prev?.wait ? prev : undefined); setInputs(""); }}>
              {preview.entries.map(item => <option key={item}>{item}</option>)}
            </select></label>}
          {mount.hosted && isScript && <>
            <Button disabled={busy || !valid} title="Use a separate run store. Activities can still have external effects." onClick={() => void perform(draft)}>Run draft</Button>
            <Button disabled={busy || dirty || conflict || !valid} onClick={() => publishSelection(false)}>Publish</Button>
          </>}
          {isScript && <Button variant="primary" disabled={busy || conflict || dirty || !valid || !!run?.task || !!run?.wait || (!!released && !current)}
            onClick={() => publishSelection(true)}><Play size={14}/>{mount.hosted ? "Publish and run" : "Run"}</Button>}
        </div>
      </div>
      {mount.hosted && active && !stale && checked === text && <div className="es-bar es-publication">
        <div className="es-row">
          <strong>Published v{active.contract.version}</strong>
          {upgrade && <StatusChip tone="warning">Dependencies changed</StatusChip>}
          {valid && !upgrade && active.contract.artifactId !== preview.artifact && <small>Draft differs</small>}
        </div>
        <div className="es-row">
          <Button size="sm" disabled={busy} onClick={()=>setReview({id:active.contract.id,start:false})}>Compare</Button>
          <Button size="sm" disabled={busy} onClick={()=>launch(active.contract,inputText())}>Run published</Button>
        </div>
      </div>}
      {mount.hosted && valid && (published === preview.artifact || !!preview.dependencies?.length) &&
        <div className="es-result es-row" role="status">
          {published === preview.artifact && <strong>Published {preview.id}{preview.version && " v" + preview.version} · No run started</strong>}
          {preview.dependencies?.map(d => <span key={d.id}>{upgrade ? "Draft calls" : "Calls"} {d.name} · v{d.version} · {d.id}</span>)}
        </div>}
      {run && <div className="es-result" role="status">
        <div className="es-bar"><strong>{run.entry} · {run.task ? "Approval requested from " + run.owner : run.wait ? "Waiting for " + run.wait.key : run.status}</strong>
          {run.task && <div className="es-row">{["held", "approved"].map(value =>
            <Button key={value} disabled={busy} variant={value === "approved" ? "primary" : "default"} onClick={() => void perform(async () =>
              setRun(await request<Run>("decide", { task: run.task, value })))}>{value === "approved" ? "Approve" : "Hold"}</Button>)}</div>}</div>
        {run.wait && <div className="es-row es-event">
          {run.wait.stamp && <strong>{run.wait.stamp}</strong>}
          <label className="es-row">Event JSON <input value={payload} onChange={event => setPayload(event.target.value)} disabled={busy}/></label>
          <Button size="sm" disabled={busy} onClick={() => void perform(async () => {
            const next = await request<Run>("resume", {id:run.wait!.id, payload:JSON.parse(payload)});
            setRun(next); setPayload("true");
          })}>Resume</Button>
          {run.wait.description && <small>{run.wait.description}</small>}
          {!fresh && <small>Waiting in {run.file} at the pinned revision.</small>}
        </div>}
        {run.report && <div className="es-row es-checks">
          <strong>{run.report.candidate}</strong>
          {run.report.checks.map(check => <StatusChip key={check.platform} tone={check.passed ? "success" : "danger"}>
            {check.platform} {check.passed ? "passed" : "failed"}
          </StatusChip>)}
          <span>{run.report.review.blockers.length} review blockers</span>
        </div>}
        {run.status === "Running" && !run.task && run.active.length > 0 && <div className="es-activity">{run.active.map(a => a.name + " · L" + a.line).join("  /  ")}</div>}
        {run.task && !fresh && <p>Approval belongs to {run.file} at the pinned revision.</p>}
        {run.fault && <p className="es-warning">{run.fault}</p>}
        {run.registered?.map(name => <div className="es-receipt" key={name}>Registered activity · {name}</div>)}
        <small>Local run · {run.virtualMilliseconds ? (run.virtualMilliseconds / 1000) + "s simulated · " : ""}Pinned source {run.revision.slice(0, 10)} · Run {run.runId}</small>
        {run.report && <details><summary>Review evidence</summary><pre>{JSON.stringify(run.report, null, 2)}</pre></details>}
        {run.output != null && <pre>{JSON.stringify(run.output, null, 2)}</pre>}
      </div>}
      <div className="es-panes">
        <div className="es-pane">
          <div className="es-bar"><h2><Code2 size={16}/>Source</h2>
            <div className="es-row">
              <small>{current ? current.id + " · " + current.version : preview?.id ?? (isScript ? "ElsaScript" : "External definition")}</small>
              {isScript && <>
                {file.writable && <Button size="sm" disabled={!editable} onClick={() => nav.current?.suggest()}>Suggest</Button>}
                <Button size="sm" onClick={() => nav.current?.define()}>Definition</Button>
                {file.writable && <Button size="sm" disabled={!editable || !valid} onClick={format}>Format</Button>}
              </>}
            </div>
          </div>
          <ScriptLink.Provider value={{colors, issue:problem, nav, cursor:setCursor, format, running,
            save:() => {if (dirty && editable) void perform(save);}}}>
          <StudioCodeEditor key={file.name} document={{ uri: "elsa://local/" + file.name, value: text,
            language: isScript ? "elsascript" : file.name.endsWith(".cs") ? "csharp" : "json" }}
            languageAdapter={isScript ? scriptAdapter : file.name.endsWith(".cs") ? csAdapter : jsonLanguageAdapter}
            ariaLabel="Workflow source" readOnly={!editable} minHeight="330px"
            onChange={doc => { if (editable && doc.value !== text) { setUndo([]); change(doc.value); } }}
            diagnostics={!isScript && problem ? [{ severity: "error", message: problem.message, startLineNumber: problem.line ?? 1 }] : []} />
          </ScriptLink.Provider>
          {isScript && <details><summary>{mount.hosted ? "Workflow inputs" : "Local run inputs"}</summary>
            <textarea aria-label="Input JSON" rows={5} value={inputs || JSON.stringify(preview?.inputs ?? {}, null, 2)}
              onChange={e => setInputs(e.target.value)}/>
            <small>{mount.hosted ? "Run draft uses a separate store and the current editor text. Activities can still have external effects. Run published uses the existing version."
              : "The release parser runs locally. Reviews and platform checks are simulated."}</small>
          </details>}
        </div>
        <div className="es-pane">
          <div className="es-bar"><h2><GitFork size={16}/>Diagram</h2>
            <div className="es-row">
              <div className="es-switch" role="group" aria-label="Diagram view">
                <button aria-pressed={!canvas} onClick={() => setCanvas(false)}>Outline</button>
                <button aria-pressed={canvas} onClick={() => setCanvas(true)}>Studio canvas</button>
              </div>
              {undo.length > 0 && <Button size="sm" disabled={!editable} onClick={() => {
                change(undo[undo.length - 1]); setUndo(undo.slice(0, -1));
              }}><Undo2 size={14}/>Undo edit</Button>}
              {preview && !valid && <StatusChip tone="warning">{stale || problem ? "Last valid diagram" : "Checking…"}</StatusChip>}
            </div>
          </div>
          {problem && <div className="es-warning" role="alert">{problem.message}
            {problem.range && <Button size="sm" onClick={() => nav.current?.jump(problem.range!.from)}>Show error</Button>}</div>}
          {preview && canvas ? <ScriptCanvas key={file.name} trees={trees} activities={preview.activities} valid={valid}
            mapping={{running, selected, starts, jump:valid && isScript ? pos => nav.current?.jump(pos) : undefined}}/>
          : preview ? <div className="es-map" ref={map} data-stale={!valid || undefined}>
            {outline.map((tree, i) => <Tree key={i} node={tree} mapping={{running,selected,starts,
              jump:valid && isScript ? pos => nav.current?.jump(pos) : undefined, update:valid && editable ? patch : undefined}}/>)}
          </div> : !problem && <small role="status">Checking source…</small>}
        </div>
      </div>
    </> : !error && <span role="status">{mount?.hosted && library.length ? "Open Publications to inspect or run the installed workflows." : mount ? "No scripts yet. Create a script or add an .elsa file to the folder." : "Opening workspace…"}</span>}
  </section>
  </>;
}
