import React, { useEffect, useRef, useState } from "react";
import { Braces, Code2, FilePlus2, GitFork, Play, RotateCcw, Save, Undo2 } from "lucide-react";
import { StudioButton as Button, StatusChip, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import { StudioCodeEditor, jsonLanguageAdapter, plainTextLanguageAdapter } from "@elsa-workflows/studio-code-editor";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import "./styles.css";

export function register(api: ElsaStudioModuleApi) {
  const page = { id: "elsascript", label: "ElsaScript", path: "/elsascript" };
  api.navigation.add({ ...page, order: 12, placement: "build", icon: Braces });
  api.routes.add({ ...page, component: Workspace });
}

type Mount = { files: string[]; location: string; writable: boolean;
  package?: { workflows: { id: string; file: string; entry: string; version: string }[] } };
type FileState = { name: string; revision: string | null; source: string; writable: boolean };
type Edit = { start: number; literal: string };
type Step = { label: string; kind: string; children: Step[]; line?: number; timeout?: Edit };
type Preview = { diagram: Step; entry?: string; entries?: string[]; id?: string; version?: string; inputs?: unknown };
type Run = { runId: string; status: string; entry: string; output?: unknown; task?: string; owner?: string; revision: string;
  report?: { candidate: string; checks: {platform: string; passed: boolean}[]; review: {blockers: unknown[]} } };
type Issue = { message: string; line?: number };
const textAdapter = { ...plainTextLanguageAdapter, displayName: "ElsaScript" };
const csAdapter = { ...plainTextLanguageAdapter, displayName: "C#" };

async function request<T>(route: string, value?: unknown): Promise<T> {
  const response = await fetch("/innovation/" + route, {
    method: value ? "POST" : "GET",
    headers: { "X-ElsaScript": "1", "Content-Type": "application/json" },
    body: value ? JSON.stringify(value) : undefined
  });
  const result = await response.json();
  if (!response.ok) throw Object.assign(new Error(result.error ?? "Could not read the workspace."), { line: result.line });
  return result;
}

function Tree({ node, update }: { node: Step; update?: (edit: Edit, value: string) => void }) {
  const split = ["parallel", "decision"].includes(node.kind);
  const edit = node.timeout;
  return <div className={"es-node es-" + node.kind}>
    {node.label && <div className="es-label">
      <span>{node.label}</span>
      {node.line && <small>L{node.line}</small>}
    </div>}
    {edit && <label className="es-time">Reassign after
      {update ? <select aria-label="Reassign after" value={edit.literal}
        onChange={event => update(edit, event.target.value)}>
        {[...new Set(["8h", "12h", "24h", "48h", edit.literal])].map(v => <option key={v}>{v}</option>)}
      </select> : <strong>{edit.literal}</strong>}
    </label>}
    {node.children.length > 0 && <div className={split ? "es-lanes" : "es-sequence"}>
      {node.children.map((child, i) => <Tree key={i} node={child} update={update} />)}
    </div>}
    {node.kind === "parallel" && <div className="es-join">Wait for all</div>}
    {node.kind === "branch" && node.children.length === 0 && <small>Next step</small>}
  </div>;
}

function Workspace() {
  const [mount, setMount] = useState<Mount>();
  const [file, setFile] = useState<FileState>();
  const [text, setText] = useState("");
  const [entry, setEntry] = useState<string>();
  const [preview, setPreview] = useState<Preview>();
  const [problem, setProblem] = useState<Issue>();
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [creating, setCreating] = useState(false);
  const [undo, setUndo] = useState<string[]>([]);
  const [run, setRun] = useState<Run>();
  const [inputs, setInputs] = useState("");
  const dialog = useRef<HTMLDialogElement>(null);
  const newButton = useRef<HTMLButtonElement>(null);
  const dirty = file && (file.revision == null || text !== file.source);
  const editable = file?.writable && !busy;
  const isScript = file?.name.endsWith(".elsa");
  const released = mount?.package?.workflows.filter(w => w.file === file?.name);
  const current = released?.find(w => w.entry === preview?.entry);
  const valid = preview && !problem;

  function display(next: FileState, selected?: string) {
    setFile(next); setText(next.source); setEntry(selected); setPreview(undefined);
    setProblem(undefined); setUndo([]); setRun(prev => prev?.task ? prev : undefined); setInputs("");
  }
  async function perform(task: () => Promise<void>) {
    setError(""); setBusy(true);
    try { await task(); } catch (e) { setError((e as Error).message); } finally { setBusy(false); }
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
    const selected = name ?? list.files.find(f => f.endsWith(".elsa")) ?? list.files[0];
    const [next, pending] = await Promise.all([
      request<FileState>("file?name=" + encodeURIComponent(selected)), request<{run?: Run}>("pending")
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
        .then(result => { if (active) { setPreview(result); setProblem(undefined); } })
        .catch(e => { if (active) { setProblem(e); setPreview(undefined); } });
    }, 140);
    return () => { active = false; clearTimeout(timer); };
  }, [file, text, entry]);
  useEffect(() => {
    if (creating) dialog.current?.showModal();
  }, [creating]);

  function change(value: string) {
    if (value === text) return;
    setPreview(undefined); setProblem(undefined); setText(value); setRun(prev => prev?.task ? prev : undefined);
  }
  function patch(edit: Edit, value: string) {
    if (!editable || text.slice(edit.start, edit.start + edit.literal.length) !== edit.literal) return;
    setUndo([...undo, text]);
    change(text.slice(0, edit.start) + value + text.slice(edit.start + edit.literal.length));
  }
  async function save() {
    if (!file) return;
    const saved = await request<FileState>("save", { name: file.name, revision: file.revision, source: text });
    setFile(saved);
    setMount(await request<Mount>("files"));
  }
  async function start() {
    if (!file || !preview) return;
    const values = inputs.trim() ? JSON.parse(inputs) : preview.inputs;
    if (!values || typeof values !== "object" || Array.isArray(values)) throw new Error("Inputs must be a JSON object.");
    setRun(await request<Run>("run", { name: file.name, revision: file.revision, entry: preview.entry, inputs: values }));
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
  return <section className="es-workspace" aria-label="ElsaScript workspace">
    <StudioShellBreadcrumbs items={[]} current={file?.name ?? "ElsaScript"} />
    <div className="es-bar">
      <div className="es-title"><h1>ElsaScript</h1><small>{mount?.location}</small></div>
      {mount?.writable && <Button ref={newButton} disabled={busy} onClick={() => {
        if (mayLeave()) { setError(""); setCreating(true); }
      }}><FilePlus2 size={16}/>New script</Button>}
    </div>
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
        <label>Start with<select name="template"><option value="release">Release with parallel checks</option>
          <option value="greeting">Simple greeting</option></select></label>
        {error && <div role="alert">{error}</div>}
        <div className="es-row"><Button onClick={cancelCreate}>Cancel</Button>
          <Button type="submit" disabled={busy} variant="primary">Create draft</Button></div>
      </form>
    </dialog>}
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
          <StatusChip tone={dirty ? "warning" : "neutral"}>{dirty ? "Unsaved" : file.writable ? "Saved" : "Read-only"}</StatusChip>
        </div>
        <div className="es-row">
          <Button disabled={busy} onClick={() => { if (mayLeave()) void perform(() => open(file.revision ? file.name : undefined)); }}>
            <RotateCcw size={14}/>{file.revision ? "Reload" : "Discard"}</Button>
          {file.writable && <Button disabled={!dirty || busy} onClick={() => void perform(save)}><Save size={14}/>Save</Button>}
          {isScript && <Button variant="primary" disabled={busy || dirty || !valid || !!run?.task || (!!released && !current)}
            onClick={() => void perform(start)}><Play size={14}/>Run</Button>}
        </div>
      </div>
      {run && <div className="es-result" role="status">
        <div className="es-bar"><strong>{run.entry} · {run.task ? "Approval requested from " + run.owner : run.status}</strong>
          {run.task && <div className="es-row">{["held", "approved"].map(value =>
            <Button key={value} disabled={busy} variant={value === "approved" ? "primary" : "default"} onClick={() => void perform(async () =>
              setRun(await request<Run>("decide", { task: run.task, value })))}>{value === "approved" ? "Approve" : "Hold"}</Button>)}</div>}</div>
        {run.report && <div className="es-row es-checks">
          <strong>{run.report.candidate}</strong>
          {run.report.checks.map(check => <StatusChip key={check.platform} tone={check.passed ? "success" : "danger"}>
            {check.platform} {check.passed ? "passed" : "failed"}
          </StatusChip>)}
          <span>{run.report.review.blockers.length} review blockers</span>
        </div>}
        <small>Local simulation · Pinned source {run.revision.slice(0, 10)} · Run {run.runId}</small>
        {run.report && <details><summary>Review evidence</summary><pre>{JSON.stringify(run.report, null, 2)}</pre></details>}
        {run.output != null && <pre>{JSON.stringify(run.output, null, 2)}</pre>}
      </div>}
      <div className="es-panes">
        <div className="es-pane">
          <div className="es-bar"><h2><Code2 size={16}/>Source</h2>
            <small>{current ? current.id + " · " + current.version : preview?.id ?? (isScript ? "ElsaScript" : "External definition")}</small></div>
          <StudioCodeEditor key={file.name} document={{ uri: "elsa://local/" + file.name, value: text,
            language: isScript ? "elsascript" : file.name.endsWith(".cs") ? "csharp" : "json" }}
            languageAdapter={isScript ? textAdapter : file.name.endsWith(".cs") ? csAdapter : jsonLanguageAdapter}
            ariaLabel="Workflow source" readOnly={!editable} minHeight="330px"
            onChange={doc => { if (editable && doc.value !== text) { setUndo([]); change(doc.value); } }}
            diagnostics={problem ? [{ severity: "error", message: problem.message, startLineNumber: problem.line ?? 1 }] : []} />
          {isScript && <details><summary>Local run inputs</summary>
            <textarea aria-label="Input JSON" rows={5} value={inputs || JSON.stringify(preview?.inputs ?? {}, null, 2)}
              onChange={e => setInputs(e.target.value)}/>
            <small>Fixture activities only. No external actions.</small>
          </details>}
        </div>
        <div className="es-pane">
          <div className="es-bar"><h2><GitFork size={16}/>Diagram</h2>
            <div className="es-row">
              {undo.length > 0 && <Button size="sm" disabled={!editable} onClick={() => {
                change(undo[undo.length - 1]); setUndo(undo.slice(0, -1));
              }}><Undo2 size={14}/>Undo edit</Button>}
              {preview?.entries && preview.entries.length > 1 && <select aria-label="Entry point" value={preview.entry}
                onChange={e => { setEntry(e.target.value); setPreview(undefined); setRun(prev => prev?.task ? prev : undefined); setInputs(""); }}>
                {preview.entries.map(item => <option key={item}>{item}</option>)}
              </select>}
            </div>
          </div>
          {problem ? <div className="es-warning" role="alert">{problem.message}</div> :
           preview ? <div className="es-map"><Tree node={preview.diagram} update={editable ? patch : undefined}/></div> :
           <small role="status">Checking source…</small>}
        </div>
      </div>
    </> : !error && <span role="status">Opening workspace…</span>}
  </section>;
}
