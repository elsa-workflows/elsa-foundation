import React, { useEffect, useState, useImperativeHandle } from "react"
import { MarkerType, applyNodeChanges } from "@xyflow/react"
import { GraphAuthoringCanvas } from "@workflows/canvas/GraphAuthoringCanvas"
import { activityDragDataType } from "@workflows/editor/constants"
import { setFlowchartStartNode } from "@workflows/workflow-model/flowchartStartNode"
import { arrange, connect, removeNode, portsFor, startOf } from "./flowchart"
import "./flow.css"

const fit = { padding: 0.22, maxZoom: 1.05 }
export function FlowCanvas({ root, nodes, edges, selected, select, change, insert, canvas, taken }) {
  const [instance, init] = useState(null)
  const nodeIds = nodes.map((n) => n.id).join(",")
  const [geometry, measure] = useState([])
  const [layoutVersion, refresh] = useState(0)
  useEffect(() => {
    if (!instance || !nodes.length) return
    const frame = requestAnimationFrame(() => instance.fitView(fit))
    return () => cancelAnimationFrame(frame)
  }, [instance, nodes.length, layoutVersion, nodeIds])
  useImperativeHandle(
    canvas,
    () => ({
      focusStep(id) {
        const node = instance?.getNode(id)
        if (node) instance.fitView({ nodes: [node], maxZoom: 1, duration: 180 })
      },
    }),
    [instance],
  )
  const rendered = nodes.map((node) => {
    const local = geometry.find((n) => n.id === node.id)
    return {
      ...node,
      selected: node.id === selected,
      measured: local?.measured,
      dragging: local?.dragging,
      position: local?.dragging ? local.position : node.position,
    }
  })
  function drop(e) {
    e.preventDefault()
    if (!instance) return
    const at = instance.screenToFlowPosition({ x: e.clientX, y: e.clientY })
    insert(e.dataTransfer.getData(activityDragDataType), { x: at.x - 120, y: at.y - 36 })
  }
  return (
    <GraphAuthoringCanvas
      canvasProps={{
        onDragOver: (e) => {
          e.preventDefault()
          e.dataTransfer.dropEffect = "copy"
        },
        onDrop: drop,
      }}
      onAutoLayout={() => {
        change(arrange(root), selected)
        refresh((n) => n + 1)
      }}
      overlays={!nodes.length && <p className="empty-chart">Choose an activity to start your flowchart.</p>}
      reactFlowProps={{
        nodes: rendered,
        edges: edges.map((edge) => {
          const active = taken?.includes(edge.source + "." + edge.sourceHandle)
          const color = active ? "#0c956a" : "#6682a7"
          return {
            ...edge,
            style: { stroke: color, strokeWidth: active ? 3 : 2 },
            markerEnd: { type: MarkerType.ArrowClosed, color },
          }
        }),
        onInit: init,
        fitView: true,
        fitViewOptions: fit,
        selectionOnDrag: false,
        panOnDrag: true,
        multiSelectionKeyCode: null,
        deleteKeyCode: null,
        edgesReconnectable: false,
        onNodesChange: (changes) => {
          const updates = changes.filter((c) => c.type === "dimensions" || c.type === "position")
          if (updates.length) measure(applyNodeChanges(updates, rendered))
        },
        onNodeDragStop: (_, node) =>
          change(
            {
              ...root,
              layout: root.layout.map((p) =>
                p.nodeId === node.id ? { nodeId: node.id, ...node.position } : p,
              ),
            },
            node.id,
          ),
        onNodeClick: (_, node) => select(node.id),
        onPaneClick: () => select(null),
        isValidConnection: ({ source, target }) => !!source && !!target && source !== target,
        onConnect: ({ source, sourceHandle, target }) =>
          change(connect(root, source, sourceHandle ?? "Done", target), source),
        onEdgeDoubleClick: (_, edge) =>
          change(connect(root, edge.source, edge.sourceHandle, null), edge.source),
      }}
    />
  )
}

export function Routing({ root, step, steps, items, edges, change }) {
  const id = step.nodeId
  const item = items.get(step.activityVersionId)
  const outgoing = edges.filter((edge) => edge.source === id)
  const ports = new Set([...portsFor(item), ...outgoing.map((edge) => edge.sourceHandle)])
  return (
    <section className="routing">
      <h3>Connections</h3>
      {[...ports].map((port) => (
        <label key={port} className="visual-field">
          {port}
          <select
            aria-label={port + " connection"}
            value={outgoing.find((edge) => edge.sourceHandle === port)?.target ?? ""}
            onChange={(e) => change(connect(root, id, port, e.target.value), id)}
          >
            <option value="">No connection</option>
            {steps.map(
              (s, i) =>
                s.nodeId !== id && (
                  <option key={s.nodeId} value={s.nodeId}>
                    {i + 1}. {items.get(s.activityVersionId)?.displayName ?? "Missing activity"}
                  </option>
                ),
            )}
          </select>
        </label>
      ))}
      <div>
        {startOf(root) === id ? (
          <b>Start activity</b>
        ) : (
          <button className="outline" onClick={() => change(setFlowchartStartNode(root, id), id)}>
            Make start
          </button>
        )}
        <button onClick={() => change(removeNode(root, id), null)}>Delete step</button>
      </div>
    </section>
  )
}
