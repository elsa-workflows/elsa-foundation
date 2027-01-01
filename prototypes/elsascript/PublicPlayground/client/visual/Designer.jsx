import React, { useEffect, useMemo, useRef, useState } from "react"
import { ChevronDown, Network, ListOrdered, Download, Play, Save, Square, Workflow, X } from "lucide-react"
import { SequenceDesigner } from "@workflows/canvas/SequenceDesigner"
import { buildCanvas, resolveScope } from "@workflows/workflow-model/workflowAdapter"
import { Output } from "../log"
import { DefinitionFiles } from "./DefinitionFiles"
import {
  approvalFlow,
  stepLimit,
  catalogFor,
  newStep,
  readSnapshot,
  replaceSteps,
  snapshot,
  starter,
  stepsOf,
  usesScript,
} from "./definition"
import { compile } from "./compile"
import { Palette } from "./Palette"
import { Inspector } from "./Inspector"
import { FlowCanvas, Routing } from "./FlowCanvas"
import { isFlow, providers } from "./flowchart"
import "./designer.css"

const modes = ["Activities", "Canvas", "Properties"]
function summary(node) {
  return node.inputs
    .map((i) => (i.value.expressionType === "Literal" ? String(i.value.value) : "Previous result"))
    .join(" · ")
}
function attempt(fn) {
  try {
    return fn()
  } catch (e) {
    return { error: e.message }
  }
}

export default function Designer({
  flow,
  toggleFlow,
  library,
  source,
  exports,
  draft,
  setDraft,
  execute,
  busy,
  event,
  result,
  answer,
  clear,
  status,
  stop,
  editScript,
  showExample,
  restoreScript,
}) {
  const catalog = useMemo(() => catalogFor(library, exports, flow), [library, exports, flow])
  const items = useMemo(() => new Map(catalog.map((x) => [x.activityVersionId, x])), [catalog])
  const noun = flow ? "Flowchart" : "Sequence"
  const other = flow ? "Sequence" : "Flowchart"
  const storageKey = flow ? "elsa.playground.flowchart.v1" : "elsa.playground.visual.v1"
  const example = () => (flow ? approvalFlow(catalog) : starter(catalog))
  const [initial] = useState(example)
  const root = draft?.root ?? initial,
    steps = stepsOf(root)
  const selected = draft?.selected === undefined ? steps[0]?.nodeId : draft.selected
  const index = steps.findIndex((s) => s.nodeId === selected),
    step = steps[index]
  const [pane, show] = useState("Canvas"),
    [insertAt, place] = useState(null),
    [guide, guideVisible] = useState(true)
  const [files, manage] = useState(false),
    [notice, report] = useState(""),
    [error, fail] = useState("")
  const canvas = useRef(null)
  const plan = useMemo(() => attempt(() => compile(root, items, source)), [root, items, source])
  const { nodes, edges } = buildCanvas(resolveScope(root, []), catalog, root.layout ?? [], summary)
  const data = useMemo(() => snapshot(root, source), [root, source])
  const dirty = draft?.baseline !== undefined && draft.baseline !== data
  const ready = status === "Ready"
  const attached = usesScript(root)
  const missingExport =
    attached &&
    steps.some((s) => s.activityVersionId.startsWith("ElsaScript.") && !items.has(s.activityVersionId))
  const select = (id, focus = false) => {
    setDraft({ ...draft, root, selected: id })
    place(null)
    show(focus ? "Canvas" : id ? "Properties" : "Canvas")
    if (focus && flow) requestAnimationFrame(() => canvas.current?.focusStep(id))
    else if (focus)
      requestAnimationFrame(() =>
        canvas.current
          ?.querySelectorAll(".wf-sequence-group")
          [steps.findIndex((s) => s.nodeId === id)]?.scrollIntoView({ block: "nearest" }),
      )
  }
  function replace(next, id) {
    change(replaceSteps(root, next), id)
  }
  function change(next, id) {
    clear()
    report("")
    fail("")
    place(null)
    setDraft({ root: next, selected: id, baseline: draft?.baseline ?? data })
  }
  function insert(id, at = insertAt ?? steps.length) {
    const item = items.get(id)
    if (!item?.supported || busy) return
    addNode(newStep(item), at)
  }
  function addNode(node, at) {
    if (steps.length >= stepLimit) {
      fail(`Use up to ${stepLimit} steps in one browser workflow.`)
      return
    }
    if (flow) {
      const position =
        typeof at === "object"
          ? at
          : { x: 0, y: steps.length ? Math.max(...root.layout.map((p) => p.y)) + 180 : 0 }
      change(
        {
          ...replaceSteps(root, [...steps, node]),
          layout: [...root.layout, { nodeId: node.nodeId, ...position }],
        },
        node.nodeId,
      )
      show("Canvas")
      return
    }
    replace(steps.toSpliced(at, 0, node), node.nodeId)
    show("Canvas")
    requestAnimationFrame(() =>
      canvas.current?.querySelectorAll(".wf-sequence-group")[at]?.scrollIntoView({ block: "nearest" }),
    )
  }
  function move(id, to) {
    const from = steps.findIndex((n) => n.nodeId === id)
    if (from < 0) return
    const remaining = steps.toSpliced(from, 1)
    replace(remaining.toSpliced(from < to ? to - 1 : to, 0, steps[from]), id)
  }
  function reset(next, script = "") {
    if (dirty && !confirm("Replace your unsaved visual changes? Save or download them first to keep a copy."))
      return
    if (script && script !== source && !restoreScript(script)) return
    setDraft({ root: next, selected: stepsOf(next)[0]?.nodeId ?? null, baseline: snapshot(next, script) })
    report("")
    fail("")
    clear()
    manage(false)
    place(null)
    show("Canvas")
  }
  function save() {
    if (data.length > 100000) {
      fail("Shorten the draft to save it.")
      return
    }
    try {
      const saved = localStorage.getItem(storageKey)
      if (
        saved &&
        saved !== data &&
        saved !== draft?.baseline &&
        !confirm("Replace the visual draft saved in this browser?")
      )
        return
      localStorage.setItem(storageKey, data)
      setDraft({ root, selected, baseline: data })
      report("Saved in this browser")
      fail("")
    } catch {
      fail("Storage is unavailable. Download your definition instead.")
    }
  }
  function load(text) {
    try {
      if (!text) throw Error("No saved draft in this browser.")
      const doc = readSnapshot(text)
      if (isFlow(doc.root) !== flow) throw Error("Switch to " + other + " to open this file.")
      reset(doc.root, doc.script)
    } catch (e) {
      fail(e.message)
      manage(false)
    }
  }
  async function run() {
    if (!ready || busy || plan.error) return
    fail("")
    report("")
    await execute("runVisual", plan.source, {}, plan.finish)
  }
  useEffect(() => {
    function keydown(e) {
      if ((e.metaKey || e.ctrlKey) && e.key === "Enter" && !files) {
        e.preventDefault()
        run()
      }
    }
    window.addEventListener("keydown", keydown)
    return () => window.removeEventListener("keydown", keydown)
  })
  function jump(call) {
    const id = plan.nodeFor?.(call.line)
    if (id) select(id, true)
    else if (usesScript(root)) editScript(plan.scriptLine(call.line))
  }
  const action = event?.call && plan.nodeFor?.(event.call.line)
  const statuses = new Map()
  for (const { call, fault } of result?.steps ?? []) {
    const id = plan.nodeFor?.(call.line)
    if (id) statuses.set(id, fault ? "Faulted" : "Completed")
  }
  for (const node of nodes) {
    const mark =
      node.id === action
        ? "Waiting"
        : (statuses.get(node.id) ??
          ((flow ? result?.route?.includes(node.id) : result?.passed) ? "Completed" : null))
    if (mark)
      node.data.runtime = {
        status: mark,
        selected: node.id === selected,
        hasBlockingIncident: false,
        incidentCount: 0,
      }
  }
  return (
    <main className="designer">
      <div className="tools">
        <button
          className="example outline"
          disabled={busy}
          onClick={() => manage(true)}
          aria-label={noun + " files"}
        >
          <Workflow />
          {noun}
          {dirty ? " *" : ""}
          <ChevronDown />
        </button>
        <button
          className="switch-design"
          disabled={busy}
          onClick={toggleFlow}
          aria-label={other}
          title={"Switch to " + other}
        >
          {flow ? <ListOrdered /> : <Network />}
          <span>{other}</span>
        </button>
        <div className="fill" />
        <small role="status">{notice}</small>
        <button
          onClick={save}
          disabled={busy || missingExport}
          aria-label="Save draft"
          title="Save one draft in this browser"
        >
          <Save />
          <span>Save draft</span>
        </button>
        <a
          className="visual-download"
          aria-label="Download definition"
          title="Download playground JSON"
          aria-disabled={missingExport}
          href={missingExport ? undefined : "data:application/json;charset=utf-8," + encodeURIComponent(data)}
          download={noun + ".playground.json"}
        >
          <Download />
          <span>Download</span>
        </a>
        {busy ? (
          <button className="outline" onClick={stop}>
            <Square />
            Stop
          </button>
        ) : !ready && status !== "Loading" ? (
          <button className="outline" onClick={stop}>
            Restart engine
          </button>
        ) : (
          <button className="primary" onClick={run} disabled={!ready || !!plan.error}>
            <Play fill="currentColor" />
            Run workflow
          </button>
        )}
      </div>
      {guide && (
        <div className="guide">
          <Workflow className="guideIcon" />
          <div className="fill">
            <div className="guideTitle">Build a {noun.toLowerCase()}</div>
            {flow
              ? "Run and approve or reject the order. Drag from an outcome to another step, or edit connections in Properties."
              : exports.length
                ? "Add an ElsaScript activity from the list. Its inputs and output come from your script."
                : "Drag an activity between steps or select it to append. Run this example and approve the order to see its decision in a message."}
          </div>
          <button aria-label="Dismiss designer tip" onClick={() => guideVisible(false)}>
            <X />
          </button>
        </div>
      )}
      <div className="pane-switch" aria-label="Designer panels">
        {modes.map((m) => (
          <button key={m} aria-pressed={pane === m} onClick={() => show(m)}>
            {m}
          </button>
        ))}
      </div>
      <div className="visual-grid" data-panel={pane} inert={busy ? true : undefined}>
        <Palette
          catalog={catalog}
          insert={insert}
          showExample={showExample}
          hasExports={exports.length > 0}
        />
        <section className="visual-surface panel">
          {insertAt !== null && (
            <div className="insert-at">
              Choose an activity for step {insertAt + 1}
              <button aria-label="Cancel insert" onClick={() => place(null)}>
                <X />
              </button>
            </div>
          )}
          {flow ? (
            <FlowCanvas
              {...{ root, nodes, edges, selected, select, change, insert, canvas }}
              taken={result?.taken}
            />
          ) : (
            <SequenceDesigner
              nodes={nodes}
              selectedNodeId={selected}
              canvasRef={canvas}
              onSelect={(id) => select(id)}
              onInsert={(i) => {
                place(i)
                show("Activities")
              }}
              onDropActivity={insert}
              onMove={move}
              onDelete={(ids) => {
                const next = steps.filter((s) => !ids.includes(s.nodeId))
                replace(next, next.find((s) => s.nodeId === selected)?.nodeId ?? next[0]?.nodeId ?? null)
              }}
              onDuplicate={(id) => {
                const i = steps.findIndex((n) => n.nodeId === id)
                addNode({ ...steps[i], nodeId: crypto.randomUUID() }, i + 1)
              }}
            />
          )}
        </section>
        <Inspector
          step={step}
          item={items.get(step?.activityVersionId)}
          earlier={providers(root, steps, index)}
          items={items}
          update={(node) => replace(steps.with(index, node), node.nodeId)}
          editScript={editScript}
        >
          {flow && step && <Routing {...{ root, step, steps, items, edges, change }} />}
        </Inspector>
      </div>
      <Output
        event={event}
        result={result}
        busy={busy}
        answer={answer}
        error={error || plan.error || result?.error || (!ready && status !== "Loading" ? status : "")}
        jump={jump}
      />
      <footer>
        <span className={"dot " + (ready ? "ready" : "")} />{" "}
        {ready ? "Runs in your browser" : status === "Loading" ? "Starting engine…" : "Engine offline"} ·
        Simulated services {usesScript(root) ? "· Saves include your script" : ""}
      </footer>
      {files && (
        <DefinitionFiles
          close={() => manage(false)}
          reset={reset}
          flow={flow}
          storageKey={storageKey}
          example={() => reset(example())}
          fail={fail}
          load={load}
        />
      )}
    </main>
  )
}
