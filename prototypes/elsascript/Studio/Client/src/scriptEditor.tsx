import React, { createContext, useContext, useLayoutEffect, useRef, useState } from "react";
import type { StudioCodeLanguageAdapter } from "@elsa-workflows/studio-code-editor";
import { Compartment, EditorState, Prec, StateEffect, StateField, Transaction } from "@codemirror/state";
import { Decoration, type DecorationSet, EditorView, hoverTooltip, keymap, lineNumbers, highlightActiveLine } from "@codemirror/view";
import { type Completion, pickedCompletion, autocompletion, completionKeymap, closeBrackets, closeBracketsKeymap, startCompletion, acceptCompletion } from "@codemirror/autocomplete";
import { indentWithTab, isolateHistory, defaultKeymap, history, historyKeymap } from "@codemirror/commands";
import { bracketMatching, indentUnit } from "@codemirror/language";
import { setDiagnostics } from "@codemirror/lint";

export type Span = { from: number; to: number; kind: string };
export type Active = { line: number; column: number; name: string };
type Info = {
  from: number; to: number; definition: number | null; hover?: string;
  signature?: {label: string; parameter?: string; documentation: string};
  items: {label: string; detail: string; kind: string; documentation: string; importText?: string; insert?: string; importAt?: number}[];
};
export type Navigation = { jump(offset: number): void; define(): void; suggest(): void };
type Link = {
  lookup?: typeof query;
  colors?: Span[]; issue?: {message: string; range?: Span}; running: Active[];
  nav: React.MutableRefObject<Navigation | null>;
  cursor(position: number): void; format(): void; save(): void;
};
export const ScriptLink = createContext<Link | null>(null);
type Engine = Awaited<ReturnType<NonNullable<StudioCodeLanguageAdapter["loadEditor"]>>>["default"];
export const scriptAdapter: StudioCodeLanguageAdapter = {
  language: "elsascript", displayName: "ElsaScript", loadEditor: async () => ({ default: ScriptEditor })
};

async function query(source: string, position: number, signal?: AbortSignal): Promise<Info | undefined> {
  try {
    const response = await fetch("/innovation/language", {
      method: "POST", headers: { "Content-Type": "application/json", "X-ElsaScript": "1" },
      body: JSON.stringify({source, position}), signal
    });
    if (response.ok) return await response.json();
  } catch { /* The document remains editable if a lookup is cancelled or unavailable. */ }
}

const normalize = (source: string) => source.replace(/\r\n/g, "\n");
// CodeMirror offsets count LF separators. The server indexes the original UTF-16 file.
function offsets(source: string) {
  const returns = Array.from(source.matchAll(/\r\n/g), m => m.index!);
  return (pos: number) => {
    let a = 0, b = returns.length;
    while (a < b) {
      const mid = (a + b) >>> 1;
      if (returns[mid] < pos) a = mid + 1; else b = mid;
    }
    return pos - a;
  };
}

// CodeMirror's sticky gutters sit at z-index 200 and obscure an inset outline.
const focusRing = EditorView.theme({
  "&.cm-focused": { outline: "none" },
  "&.cm-focused::after": {
    content: '""', position: "absolute", inset: 0, zIndex: 201, pointerEvents: "none",
    border: "2px solid var(--es-focus)", borderRadius: "inherit"
  }
});

// Map the last lexical colors through keystrokes while the next analysis is in flight.
const recolor = StateEffect.define<DecorationSet>();
const colorField = StateField.define<DecorationSet>({
  create: () => Decoration.none,
  update: (value, tr) => {
    for (const effect of tr.effects) if (effect.is(recolor)) return effect.value;
    return value.map(tr.changes);
  },
  provide: field => EditorView.decorations.from(field)
});

export function ScriptEditor(props: React.ComponentProps<Engine>) {
  const links = useContext(ScriptLink)!;
  const latest = useRef({props, links});
  latest.current = {props, links};
  const host = useRef<HTMLDivElement>(null);
  const viewRef = useRef<EditorView | null>(null);
  const [signature, setSignature] = useState<Info["signature"]>();
  const [notice, setNotice] = useState("");
  const [paint] = useState(() => new Compartment());
  const [mode] = useState(() => new Compartment());
  const access = (locked: boolean) => [EditorState.readOnly.of(locked), EditorView.editable.of(!locked)];
  useLayoutEffect(() => {
    const lookup = (source: string, pos: number, signal?: AbortSignal) => (latest.current.links.lookup ?? query)(source, pos, signal);
    let stopped = false;
    let timer: ReturnType<typeof setTimeout>;
    let hint: AbortController | undefined;
    function jump(pos: number) {
      if (stopped || pos > view.state.doc.length) return;
      view.dispatch({ selection: {anchor: pos}, effects: EditorView.scrollIntoView(pos, {y:"center"}) });
      view.focus();
    }
    async function define() {
      const snapshot = view.state;
      const pos = snapshot.selection.main.head;
      const info = await lookup(snapshot.doc.toString(), pos);
      if (stopped || view.state.doc !== snapshot.doc || view.state.selection.main.head !== pos) return;
      if (info?.definition != null) jump(info.definition);
      else setNotice(info?.hover ?? "Select a local variable or workflow call to find its definition.");
    }
    const view: EditorView = new EditorView({
      parent: host.current!,
      doc: normalize(props.document.value),
      extensions: [
        focusRing, indentUnit.of("    "), lineNumbers(), history(), closeBrackets(), bracketMatching(), highlightActiveLine(), EditorView.lineWrapping,
        EditorView.contentAttributes.of({"aria-label":props.ariaLabel, spellcheck:"false"}),
        mode.of(access(props.readOnly)), paint.of([]), colorField,
        Prec.highest(keymap.of([
          {key:"F12",run:() => {void define(); return true;}},
          {key:"Alt-Shift-f",run:() => { latest.current.links.format(); return true; }},
          {key:"Mod-s",run:() => { latest.current.links.save(); return true; }},
          // Let Escape dismiss suggestions or a selection and still release the next Tab.
          {key:"Escape",run:v => { v.setTabFocusMode(2000); return false; }},
          {key:"Tab",run:acceptCompletion},
          indentWithTab,
          ...completionKeymap
        ])),
        keymap.of([...closeBracketsKeymap,...defaultKeymap,...historyKeymap]),
        autocompletion({
          activateOnTypingDelay: 75, override: [async ctx => {
            if (ctx.state.readOnly || (!ctx.explicit && !ctx.matchBefore(/(?:[a-zA-Z_]\w*|[.@])$/))) return null;
            const controller = new AbortController();
            ctx.addEventListener("abort", () => controller.abort(), {onDocChange:true});
            const data = await lookup(ctx.state.doc.toString(), ctx.pos, controller.signal);
            if (!data || ctx.aborted || !data.items.length) return null;
            return { from: data.from, to: data.to, options: data.items.map((item): Completion => ({
              apply: item.importText ? (editor, completion, from, to) => {
                if (editor.state.readOnly) return;
                const insert = item.insert ?? item.label;
                const header = item.importText!;
                editor.dispatch({
                  changes: [{from: Math.min(item.importAt ?? 0, from), insert: header}, {from, to, insert}],
                  selection: {anchor: header.length + from + insert.length},
                  annotations: [pickedCompletion.of(completion), isolateHistory.of("full")],
                  userEvent: "input.complete"
                });
              } : undefined,
              label:item.label, type:item.kind, detail:item.detail, info:item.documentation || undefined,
              boost: item.kind === "variable" || item.kind === "property" ? 5 : 0
            })) };
          }]
        }),
        hoverTooltip(async (v, pos) => {
          const doc = v.state.doc;
          const data = await lookup(doc.toString(), pos);
          if (!data?.hover || stopped || doc !== view.state.doc) return null;
          return {pos:data.from, end:data.to, above:true, create:() => {
            const dom = document.createElement("div");
            dom.className = "es-doc"; dom.textContent = data.hover!;
            return {dom};
          }};
        }, {hoverTime:260}),
        EditorView.updateListener.of(update => {
          if (!update.docChanged && !update.selectionSet) return;
          const {props:p,links:l} = latest.current;
          const {doc,selection} = update.state;
          const pos = selection.main.head;
          const crlf = p.document.value.includes("\r\n");
          if (update.docChanged && !update.transactions.some(t => t.isUserEvent("input.format")) && !p.readOnly) {
            const value = crlf ? doc.toString().replaceAll("\n","\r\n") : doc.toString();
            p.onChange({...p.document,value});
          }
          l.cursor(pos + (crlf ? doc.lineAt(pos).number - 1 : 0));
          clearTimeout(timer);
          hint?.abort();
          setNotice(""); setSignature(undefined);
          timer = setTimeout(async () => {
            hint = new AbortController();
            const info = await lookup(doc.toString(), pos, hint.signal);
            if (!stopped && doc === view.state.doc && pos === view.state.selection.main.head)
              setSignature(info?.signature);
          }, 120);
        })
      ]
    });
    const handoff = props.fallbackSelection?.current;
    if (handoff && handoff.source === props.document.value) {
      view.dispatch({selection:handoff.selection});
      if (props.fallbackSelection) props.fallbackSelection.current = null;
    }
    viewRef.current = view;
    links.nav.current = {
      jump: offset => jump(offsets(latest.current.props.document.value)(offset)),
      define: () => void define(),
      suggest: () => { view.focus(); if (!view.state.readOnly) startCompletion(view); }
    };
    return () => {
      stopped = true; clearTimeout(timer); hint?.abort();
      links.nav.current = null; viewRef.current = null; view.destroy();
    };
  }, []);
  useLayoutEffect(() => {
    const view = viewRef.current!;
    const text = normalize(props.document.value);
    const previous = view.state.doc.toString();
    if (previous !== text) {
      // Apply the smallest replacement. Keep the current position and one native undo step.
      let from = 0, suffix = 0;
      while (from < text.length && previous[from] === text[from]) from++;
      while (suffix < Math.min(previous.length,text.length)-from && previous.at(-1-suffix) === text.at(-1-suffix)) suffix++;
      view.dispatch({changes:{from,to:previous.length-suffix,insert:text.slice(from,text.length-suffix)},
        annotations: Transaction.userEvent.of("input.format")});
    }
  }, [props.document.value]);
  useLayoutEffect(() => {
    viewRef.current!.dispatch({effects:mode.reconfigure(access(props.readOnly))});
  }, [props.readOnly]);
  useLayoutEffect(() => {
    const view = viewRef.current!;
    const toView = offsets(props.document.value);
    if (links.colors) {
      const colors = links.colors.map(s => Decoration.mark({class:"es-token-" + s.kind}).range(toView(s.from),toView(s.to)));
      view.dispatch({effects:recolor.of(Decoration.set(colors,true))});
    }
    const marks = [];
    let follow: number | undefined;
    for (const active of links.running) {
      if (active.line > view.state.doc.lines) continue;
      const line = view.state.doc.line(active.line);
      const start = line.from + active.column - 1;
      if (line.text.slice(active.column - 1, active.column - 1 + active.name.length) !== active.name) continue;
      marks.push(Decoration.mark({class:"es-executing"}).range(start,start+active.name.length));
      marks.push(Decoration.line({class:"es-live-line"}).range(line.from));
      follow = Math.max(start, follow ?? 0);
    }
    const range = links.issue?.range;
    view.dispatch({effects:paint.reconfigure(EditorView.decorations.of(Decoration.set(marks,true)))});
    view.dispatch(setDiagnostics(view.state, range ? [{from:toView(range.from),to:toView(range.to),
      severity:"error",message:links.issue!.message}] : []));
    if (follow != null && !view.hasFocus) {
      // Only scroll the code pane. Scrolling its ancestors can hide the approval and run status.
      const target = follow;
      view.requestMeasure({
        read: v => v.lineBlockAt(Math.min(target, v.state.doc.length)).top - v.scrollDOM.clientHeight * 0.53,
        write: (top, v) => { if (!v.hasFocus) v.scrollDOM.scrollTop = Math.max(0, top); }
      });
    }
  }, [links.colors, links.issue, links.running, props.document.value]);
  return <div className="studio-code-editor-rich es-script" data-studio-code-editor-surface="codemirror">
    <div ref={host}/>
    <div className="es-hint" role="status">{notice || (signature ?
      <><code>{signature.label}</code>{signature.parameter && <strong>Parameter · {signature.parameter}</strong>}</> :
      <span>{props.readOnly ? "F12 definition" : "Ctrl+Space suggestions · F12 definition · Esc then Tab to leave"}</span>)}</div>
  </div>;
}
