import React, { useLayoutEffect, useRef, useState } from "react"
import {
  ChevronRight,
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

import { useScriptGroups } from "../../Studio/Client/src/useScriptGroups"
import { presentation, sequence } from "../../Studio/Client/src/diagramModel"

const icons = { UserRound, GitBranch, Code: CodeXml, CornerDownLeft, Timer, Repeat: Repeat2, Layers }

function Steps({ items, jump, focus }) {
  return items.map(({ step, lanes, group }, index) => {
    const { title, icon, tint } = presentation(step)
    const Icon = icons[icon]
    const node = (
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
    )
    return (
      <React.Fragment key={index}>
        {group ? (
          <div className="composite" data-open={group.expanded}>
            <div className="composite-header">
              {node}
              <button
                onClick={group.toggle}
                aria-expanded={group.expanded}
                aria-label={(group.expanded ? "Collapse " : "Expand ") + title}
              >
                <ChevronRight size={17} />
              </button>
            </div>
            {group.expanded && <Steps items={group.items} jump={jump} focus={focus} />}
          </div>
        ) : (
          node
        )}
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

// Touch and trackpads use the native scroll container. Capture the mouse only
// after movement so a click on an activity still navigates to its source.
function Canvas({ children }) {
  const canvas = useRef(null)
  const drag = useRef(null)
  useLayoutEffect(() => {
    const element = canvas.current
    const resize = new ResizeObserver(() => {
      element.scrollLeft = (element.scrollWidth - element.clientWidth) / 2
    })
    resize.observe(element)
    resize.observe(element.firstElementChild)
    return () => resize.disconnect()
  }, [children.type])

  function start(e) {
    if (e.pointerType !== "mouse" || e.button !== 0) return
    const { scrollLeft, scrollTop } = e.currentTarget
    drag.current = { x: e.clientX, y: e.clientY, scrollLeft, scrollTop }
  }
  function pan(e) {
    const origin = drag.current
    if (!origin || !(e.buttons & 1)) return
    const dx = e.clientX - origin.x,
      dy = e.clientY - origin.y
    const element = e.currentTarget
    if (!element.hasPointerCapture(e.pointerId)) {
      if (Math.hypot(dx, dy) < 4) return
      element.setPointerCapture(e.pointerId)
    }
    element.scrollTo(origin.scrollLeft - dx, origin.scrollTop - dy)
  }
  function stop() {
    drag.current = null
  }
  return (
    <div
      className="canvas"
      ref={canvas}
      tabIndex={0}
      role="region"
      aria-label="Workflow diagram"
      onPointerDown={start}
      onPointerMove={pan}
      onPointerUp={stop}
      onPointerCancel={stop}
    >
      {children}
    </div>
  )
}

export function Diagram({ tree, activities, jump, focus }) {
  const groups = useScriptGroups(activities)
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
      <Canvas>
        {tree ? (
          <div className="flow" style={{ zoom }}>
            <div className="start">
              <Play size={12} fill="currentColor" /> Start
            </div>
            <Steps items={sequence([tree], false, groups)} focus={focus} jump={jump} />
          </div>
        ) : (
          <p className="muted">The diagram appears when the script compiles.</p>
        )}
      </Canvas>
    </section>
  )
}
