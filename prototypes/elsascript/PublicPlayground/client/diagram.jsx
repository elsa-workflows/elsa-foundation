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

import { presentation, sequence } from "../../Studio/Client/src/diagramModel"

const icons = { UserRound, GitBranch, Code: CodeXml, CornerDownLeft, Timer, Repeat: Repeat2, Layers }

function Steps({ items, jump, focus }) {
  return items.map(({ step, lanes }, index) => {
    const { title, icon, tint } = presentation(step)
    const Icon = icons[icon]
    return (
      <React.Fragment key={index}>
        <button
          className={"node " + (focus?.line === step.line ? "lit" : "")}
          onClick={() => jump(step)}
          title={step.label + " · Line " + step.line}
        >
          <span className={"symbol " + tint}>
            <Icon size={17} />
          </span>
          <span>{title}</span>
        </button>
        {lanes.length > 0 && (
          <div className="fork">
            {lanes.map((lane, i) => (
              <div className="lane" key={i}>
                <small>{lane.title}</small>
                <Steps items={lane.items} jump={jump} focus={focus} />
              </div>
            ))}
          </div>
        )}
      </React.Fragment>
    )
  })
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
            <Steps items={sequence([tree])} focus={focus} jump={jump} />
          </div>
        ) : (
          <p className="muted">The diagram appears when the script compiles.</p>
        )}
      </div>
    </section>
  )
}
