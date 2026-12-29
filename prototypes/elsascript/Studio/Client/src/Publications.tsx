import React, { useEffect, useRef, useState } from "react";
import { StudioButton as Button, StatusChip } from "@elsa-workflows/studio-ui";

type Shape = { name:string; element?:Shape; fields?:Record<string,Shape>; optional?:boolean; choices?:string[]; omittable?:string[] };
export type Contract = { id:string; name:string; artifactId:string; version:string; parameters:string[]; signature:{inputs:Shape[]; result:Shape} };
export type Publication = { contract:Contract; dependencies:Contract[]; source?:string };
export type Proposal = { id?:string; name?:string; parameters?:string[]; signature?:Contract["signature"]; artifact?:string; version?:string; dependencies?:Contract[] };

function type(s:Shape):string {
  const shape = s.element ? type(s.element) + "[]" : s.fields
    ? "{ " + Object.entries(s.fields).map(([k,v]) => k + (s.omittable?.includes(k) ? "?" : "") + ": " + type(v)).join(", ") + " }"
    : s.choices?.join(" | ") ?? s.name;
  return shape + (s.optional ? "?" : "");
}

function signature(c:Proposal) {
  const sig = c.signature;
  if (!sig) return "";
  return c.name + "(" + sig.inputs.map((s,i) => c.parameters?.[i] + ": " + type(s)).join(", ") + ") → " + type(sig.result);
}

export function changedPins(live:Publication, next:Proposal) {
  const pins = next.dependencies ?? [];
  return live.dependencies.length !== pins.length || live.dependencies.some(d => !pins.some(p => p.artifactId === d.artifactId));
}

function SourceChange({before,after}:{before:string;after:string}) {
  if (before === after) return <small>Source unchanged</small>;
  const old = before.split("\n"), draft = after.split("\n");
  let start=0, end=0;
  while (start < old.length && old[start] === draft[start]) start++;
  while (end < Math.min(old.length,draft.length)-start && old[old.length-end-1] === draft[draft.length-end-1]) end++;
  return <section><h2>Source changes · line {start + 1}</h2>
    <pre>{old.slice(start,old.length-end).map((s,i)=><del key={i}>− {s}{"\n"}</del>)}
      {draft.slice(start,draft.length-end).map((s,i)=><ins key={i}>+ {s}{"\n"}</ins>)}</pre></section>;
}

export function Publications({items, initial, proposal, source, inputs, close, launch, apply, startAfter, issue}: {
  items:Publication[]; initial:string; proposal?:Proposal; source:string; inputs:string; close:()=>void;
  launch:(c:Contract, json:string)=>void; apply?:(start:boolean)=>void; startAfter:boolean; issue?:string;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [id, choose] = useState(initial || items[0]?.contract.id);
  const [payload, edit] = useState<string>();
  const live = items.find(row => row.contract.id === id);
  const next = proposal?.id === id ? proposal : undefined;
  const users = items.filter(row=>row.dependencies.some(d=>d.id===id));
  useEffect(() => { dialog.current?.showModal(); }, []);
  const select = (value:string) => { choose(value); edit(undefined); };
  const ids = [...new Set([...(live?.dependencies ?? []), ...(next?.dependencies ?? [])].map(d=>d.id))];
  const value = payload ?? (id === initial ? inputs : "{}");
  return <dialog className="es-publications" ref={dialog} aria-label="Published workflows" onCancel={close}>
    <header className="es-bar"><h1>Published workflows</h1><Button onClick={close}>Close</Button></header>
    {!live ? <p>No publications yet. Publish a saved workflow to see its callers and dependencies.</p> : <>
      <div className="es-bar">
        <select aria-label="Published workflow" value={id} onChange={e=>select(e.target.value)}>
          {items.map(p=><option key={p.contract.id} value={p.contract.id}>{p.contract.id} · v{p.contract.version}</option>)}
        </select>
        <small>Artifact {live.contract.artifactId.slice(0,10)}</small>
      </div>
      <section>
        <div className="es-bar"><h2>Published · v{live.contract.version}
            {next && next.artifact !== live.contract.artifactId && <span> → Draft v{next.version}</span>}
          </h2>
          {next && <StatusChip tone={next.artifact === live.contract.artifactId ? "neutral" : "warning"}>
            {next.artifact === live.contract.artifactId ? "Up to date" : changedPins(live,next) ? "Dependencies changed" : "Draft changed"}
          </StatusChip>}
        </div>
        <code>{signature(live.contract)}</code>
        {next && signature(live.contract) !== signature(next) && <>
          <h2>Draft contract</h2><code>{signature(next)}</code></>}
        {id === initial && issue && <div role="alert">{issue}</div>}
      </section>
      {!!ids.length && <section><h2>Dependencies</h2>
        {ids.map(key=>{
          const pin = live.dependencies.find(x=>x.id===key);
          const proposed = next?.dependencies?.find(x=>x.id===key);
          const available = items.find(x=>x.contract.id===key)?.contract;
          const target = next ? proposed : available;
          const drift = pin && target && pin.artifactId !== target.artifactId;
          const major = pin && available && pin.version.split(".")[0] !== available.version.split(".")[0];
          return <div key={key} className="es-dependency">
            <div className="es-bar"><strong>{key}</strong>
              <StatusChip tone={drift || !pin || !target ? "warning" : "neutral"}>
                {!pin ? "New call" : next && !proposed ? "Removed" : !available ? "Retained only" :
                  major ? "Major version change" : drift ? next ? "Upgrade available" : "Different version available" : "Current"}
              </StatusChip>
            </div>
            <div className="es-pins">{pin && <span>Pinned v{pin.version}</span>}
              {target && <span>{next ? "Proposed" : "Available"} v{target.version}</span>}
              {next && available && !proposed && <span>Available v{available.version}</span>}</div>
            {pin && <code>{signature(pin)}</code>}
            {target && (!pin || signature(pin) !== signature(target)) && <>{pin && <strong>Contract changed</strong>}<code>{signature(target)}</code></>}
            {pin && target && drift && signature(pin) === signature(target) && <small>Contract unchanged</small>}
          </div>;
        })}
      </section>}
      {!!users.length && <section><h2>Used by · {users.length}</h2>
        {users.map(row=><div key={row.contract.id} className="es-bar">
          <Button size="sm" onClick={()=>select(row.contract.id)}>{row.contract.id}</Button>
          <span>Pinned v{row.dependencies.find(x=>x.id===id)!.version}</span>
        </div>)}
      </section>}
      {next && live.source != null && <SourceChange before={live.source} after={source}/>}
      {live.source != null && <details><summary>Published source</summary><pre>{live.source}</pre></details>}
      <details><summary>Published workflow inputs</summary>
        <textarea rows={4} aria-label="Published inputs" value={value} onChange={e=>edit(e.target.value)}/>
      </details>
      {next && apply && startAfter && <small>The update runs with the inputs from the editor.</small>}
      <footer className="es-bar">
        <Button onClick={()=>launch(live.contract,value)}>Run published</Button>
        {next && apply && next.artifact !== live.contract.artifactId &&
          <Button variant="primary" onClick={()=>apply(startAfter)}>{startAfter ? "Publish update and run" : "Publish update"}</Button>}
      </footer>
    </>}
  </dialog>;
}
