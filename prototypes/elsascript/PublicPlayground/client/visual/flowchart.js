import {
  createActivityNode,
  createWorkflowEdge,
  flowchartEdges,
  updateScopeActivities,
  withFlowchartConnections,
} from "@workflows/workflow-model/workflowAdapter"
import { flowchartStructureKind, setFlowchartStartNode } from "@workflows/workflow-model/flowchartStartNode"
import { computeAutoLayout } from "@workflows/canvas/workflowLayout"

export const isFlow = (root) => root?.structure?.kind === flowchartStructureKind
export const startOf = (root) => root.structure.payload.startNodeId
export const portsFor = (item) =>
  item?.activityVersionId === "HumanTasks.requestApproval"
    ? ["Approve", "Reject"]
    : item?.ports.result.type === "Bool"
      ? ["True", "False"]
      : ["Done"]

export function emptyFlow() {
  const root = createActivityNode(
    {
      displayName: "Flowchart",
      activityVersionId: "Playground.Flowchart",
      activityTypeKey: "Playground.Flowchart",
      inputs: [],
    },
    "root",
  )
  return { ...root, layout: [] }
}
export function arrange(root) {
  const nodes = root.structure.payload.activities.map((s) => ({ id: s.nodeId }))
  const layout = computeAutoLayout(nodes, flowchartEdges(root), "flowchart")
  // Read down the page to keep branches legible beside the inspector.
  const levels = [...new Set([...layout.values()].map((p) => p.x))].sort((a, b) => a - b)
  const rows = levels.map((x) =>
    nodes.filter((n) => layout.get(n.id).x === x).sort((a, b) => layout.get(a.id).y - layout.get(b.id).y),
  )
  return {
    ...root,
    layout: rows.flatMap((row, level) =>
      row.map(({ id }, index) => ({ nodeId: id, x: (index - (row.length - 1) / 2) * 338, y: level * 178 })),
    ),
  }
}
export function connect(root, source, port, target) {
  const edges = flowchartEdges(root).filter((e) => e.source !== source || e.sourceHandle !== port)
  if (target) edges.push(createWorkflowEdge(source, target, port))
  return withFlowchartConnections(root, edges)
}
export function removeNode(root, id) {
  const edges = flowchartEdges(root).filter((e) => e.source !== id && e.target !== id)
  const next = updateScopeActivities(
    root,
    [],
    root.structure.payload.activities.filter((s) => s.nodeId !== id),
  )
  return { ...withFlowchartConnections(next, edges), layout: root.layout.filter((p) => p.nodeId !== id) }
}
export function restoreFlow(nodes, payload, layout) {
  const ids = new Set(nodes.map((n) => n.nodeId))
  const invalid = () => {
    throw Error("Invalid flowchart connections or positions.")
  }
  if (nodes.length ? !ids.has(payload.startNodeId) : payload.startNodeId !== null) invalid()
  if (
    !Array.isArray(payload.connections) ||
    payload.connections.length > 2 * nodes.length ||
    !Array.isArray(layout) ||
    layout.length !== nodes.length
  )
    invalid()
  const used = new Set()
  const edges = payload.connections.map(({ source, target }) => {
    const key = source?.nodeId + "." + source?.port
    if (
      !ids.has(source?.nodeId) ||
      !ids.has(target?.nodeId) ||
      used.has(key) ||
      source.nodeId === target.nodeId ||
      !["Done", "Approve", "Reject", "True", "False"].includes(source.port)
    )
      invalid()
    used.add(key)
    return createWorkflowEdge(source.nodeId, target.nodeId, source.port)
  })
  let root = updateScopeActivities(emptyFlow(), [], nodes)
  if (nodes.length) root = setFlowchartStartNode(root, payload.startNodeId)
  return {
    ...withFlowchartConnections(root, edges),
    layout: layout.map(({ nodeId, x, y }) => {
      if (!ids.delete(nodeId) || ![x, y].every((v) => Number.isFinite(v) && Math.abs(v) <= 100000)) invalid()
      return { nodeId, x, y }
    }),
  }
}

function reachable(starts, edges, omit) {
  const seen = new Set(),
    pending = [...starts]
  while (pending.length) {
    const id = pending.pop()
    if (!id || seen.has(id) || id === omit) continue
    seen.add(id)
    for (const edge of edges) if (edge.source === id) pending.push(edge.target)
  }
  return seen
}

// A result can be read only if every path from the start to the reader passes its producer.
// Preserve original indices for generated variables even when cards are moved or reconnected.
export function providers(root, steps, index) {
  if (!isFlow(root)) return steps.slice(0, index)
  const edges = flowchartEdges(root),
    start = startOf(root),
    target = steps[index]?.nodeId
  if (!reachable([start], edges).has(target)) return []
  return steps.map((s) =>
    s.nodeId !== target && !reachable([start], edges, s.nodeId).has(target) ? s : null,
  )
}

export function routesFor(root, steps, items) {
  const edges = flowchartEdges(root)
  const start = startOf(root)
  const fromStart = reachable([start], edges)
  const indexOf = (id) => steps.findIndex((s) => s.nodeId === id) + 1
  const routes = steps.map(({ nodeId, activityVersionId }, i) => {
    const item = items.get(activityVersionId)
    if (!item) throw Error("Missing activity. Check the current script and its exports.")
    const ports = portsFor(item),
      links = edges.filter((e) => e.source === nodeId)
    const label = "Step " + (i + 1) + " · " + item.displayName
    if (!fromStart.has(nodeId)) throw Error(label + " needs a connection from the start path.")
    if (!links.length) return []
    if (links.some((e) => !ports.includes(e.sourceHandle)))
      throw Error(label + " has an obsolete outcome. Remove its connection.")
    return ports.map((port) => {
      const edge = links.find((e) => e.sourceHandle === port)
      if (!edge) throw Error(label + " needs a " + port + " connection.")
      return indexOf(edge.target)
    })
  })
  const ends = steps.filter((_, i) => !routes[i].length).map((s) => s.nodeId)
  if (
    reachable(
      ends,
      edges.map(({ source, target }) => ({ source: target, target: source })),
    ).size !== steps.length
  )
    throw Error("Every loop needs a way to reach a final step.")
  return { start: indexOf(start), routes }
}
