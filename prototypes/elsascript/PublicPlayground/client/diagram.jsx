import React, { useState } from "react"
import {
  UserRound,
  GitBranch,
  CodeXml,
  CornerDownLeft,
  Timer,
  Play,
  Repeat2,
  Layers,
  Minus,
  Plus,
  Workflow,
} from "lucide-react"

const kinds = {
  decision: [GitBranch, "amber"],
  group: [Repeat2, "blue"],
  loop: [Repeat2, "blue"],
  parallel: [Layers, "blue"],
  step: [CornerDownLeft, "green"],
  call: [CodeXml, "blue"],
  requestApproval: [UserRound, "purple"],
  delay: [Timer, "amber"],
}

function Step({ item, jump, focus }) {
  const { kind, label, children, line } = item
  const [Icon, tint] = kinds[label] ?? kinds[kind] ?? [CodeXml, "blue"]
  const branches = children.filter((x) => x.kind === "branch")
  const nested = children.filter((x) => x.kind !== "branch")
  const sequence = nested.map((x, i) => <Step key={i} item={x} jump={jump} focus={focus} />)
  if (kind === "block" || kind === "branch") return sequence
  const action = kind === "loop" || kind === "group"
  return (
    <>
      {!action && sequence}
      <button
        className={"node " + (focus?.line === line ? "lit" : "")}
        onClick={() => jump(item)}
        title={label + " · Line " + line}
      >
        <span className={"symbol " + tint}>
          <Icon size={17} />
        </span>
        <span>{kind === "decision" ? label.slice(3) + "?" : label}</span>
      </button>
      {action && sequence}
      {branches.length > 0 && (
        <div className="fork">
          {branches.map((branch, i) => (
            <div className="lane" key={i}>
              <small>{kind === "decision" ? (i ? "No" : "Yes") : branch.label}</small>
              <Step item={branch} jump={jump} focus={focus} />
            </div>
          ))}
        </div>
      )}
    </>
  )
}

export function Diagram({ tree, jump, focus }) {
  const [zoom, setZoom] = useState(1)
  return (
    <section className="diagram panel">
      <div className="bar">
        <Workflow size={17} /> Diagram
        <div className="fill" />
        <button aria-label="Zoom out" disabled={zoom <= 0.5} onClick={() => setZoom(zoom - 0.125)}>
          <Minus />
        </button>
        <button aria-label="Reset zoom" onClick={() => setZoom(1)}>
          {Math.round(zoom * 100)}%
        </button>
        <button aria-label="Zoom in" disabled={zoom >= 1.5} onClick={() => setZoom(zoom + 0.125)}>
          <Plus />
        </button>
      </div>
      <div className="canvas">
        {tree ? (
          <div className="flow" style={{ zoom }}>
            <div className="start">
              <Play size={12} fill="currentColor" /> Start
            </div>
            <Step item={tree} focus={focus} jump={jump} />
          </div>
        ) : (
          <p className="muted">The diagram appears when the script compiles.</p>
        )}
      </div>
    </section>
  )
}
