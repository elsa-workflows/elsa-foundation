import { createActivityNode, resolveScope } from "@workflows/workflow-model/workflowAdapter"
import { buildBpmnCanvas, readBpmnElements, readBpmnSequenceFlows } from "@workflows/bpmn/bpmnAdapter"
import { computeAutoLayout } from "@workflows/canvas/workflowLayout"
import { catalogFor, newStep, stepsOf, stepLimit, inputOf } from "../definition"

export const elements = readBpmnElements,
  flows = readBpmnSequenceFlows
export const shapes = new Map([
  ["startEvent", "Start event"],
  ["endEvent", "End event"],
  ["parallelGateway", "Parallel gateway"],
  ["exclusiveGateway", "Exclusive gateway"],
  ["intermediateCatchEvent", "Timer"],
  ["userTask", "User task"],
  ["serviceTask", "Service task"],
  ["task", "Task"],
])
export const taskTypes = ["userTask", "serviceTask", "task"]
export const approvalId = "HumanTasks.requestApproval"
export function palette(library) {
  return [
    ...Array.from(shapes, ([name, displayName]) => ({
      name,
      displayName,
      module: "BPMN",
      activityVersionId: name,
      supported: true,
    })).filter((x) => !taskTypes.includes(x.name)),
    ...catalogFor(library, []).filter((item) => item.simulated),
  ]
}
export function emptyProcess() {
  const root = createActivityNode(
    {
      displayName: "BPMN",
      activityVersionId: "Playground.BpmnProcess",
      activityTypeKey: "Playground.BpmnProcess",
      inputs: [],
    },
    "root",
  )
  return { ...root, layout: [], processId: "Process_1", processName: "" }
}
export function patch(root, values) {
  return { ...root, structure: { ...root.structure, payload: { ...root.structure.payload, ...values } } }
}
export function revise(root, element, child) {
  const prior = elements(root).find((e) => e.elementId === element.elementId)
  const activities = stepsOf(root).filter((a) => a.nodeId !== prior.childNodeId)
  if (child) activities.push(child)
  const updated = { ...element, childNodeId: child?.nodeId }
  return patch(root, { activities, elements: elements(root).map((e) => (e === prior ? updated : e)) })
}
export function add(root, item, at) {
  const elementId = "Node_" + crypto.randomUUID()
  const child = item.module === "BPMN" ? null : newStep(item)
  const elementType = child ? (item.activityVersionId === approvalId ? "userTask" : "serviceTask") : item.name
  const el = {
    elementId,
    elementType,
    name: child ? item.displayName : shapes.get(elementType),
    childNodeId: child?.nodeId,
  }
  if (elementType === "intermediateCatchEvent") el.duration = "PT1H"
  const position =
    typeof at === "object"
      ? at
      : { x: 0, y: root.layout.length ? Math.max(...root.layout.map((p) => p.y)) + 132 : 0 }
  const next = patch(root, {
    elements: [...elements(root), el],
    activities: child ? [...stepsOf(root), child] : stepsOf(root),
  })
  return [{ ...next, layout: [...root.layout, { nodeId: elementId, ...position }] }, elementId]
}
export function remove(root, el) {
  const id = el.elementId
  const next = patch(root, {
    elements: elements(root).filter((e) => e !== el),
    activities: stepsOf(root).filter((a) => a.nodeId !== el.childNodeId),
    sequenceFlows: flows(root).filter((f) => f.sourceRef !== id && f.targetRef !== id),
  })
  return { ...next, layout: root.layout.filter((p) => p.nodeId !== id) }
}
export function outgoing(root, id) {
  return flows(root).filter((f) => f.sourceRef === id)
}
export function connect(root, sourceRef, targetRef, oldId) {
  const source = elements(root).find((e) => e.elementId === sourceRef)
  const prior = flows(root).find((f) => f.flowId === oldId)
  if (!targetRef) return patch(root, { sequenceFlows: flows(root).filter((f) => f !== prior) })
  if (!canLink(root, sourceRef, targetRef, oldId)) return root
  const current = outgoing(root, sourceRef)
  const decision = source.elementType === "exclusiveGateway"
  const edge = prior
    ? { ...prior, targetRef }
    : {
        flowId: "Flow_" + crypto.randomUUID(),
        sourceRef,
        targetRef,
        isDefault: decision && current.some((f) => !f.isDefault),
      }
  if (decision && !edge.isDefault) edge.conditionOutcome = "approved"
  return patch(root, {
    sequenceFlows: prior ? flows(root).map((f) => (f === prior ? edge : f)) : [...flows(root), edge],
  })
}
export function swapOutcomes(root, id) {
  return patch(root, {
    sequenceFlows: flows(root).map((f) =>
      f.sourceRef !== id
        ? f
        : {
            ...f,
            isDefault: !f.isDefault,
            conditionOutcome: f.isDefault ? "approved" : undefined,
          },
    ),
  })
}
export function canLink(root, source, target, except) {
  const from = elements(root).find((e) => e.elementId === source),
    to = elements(root).find((e) => e.elementId === target)
  if (!from || !to || source === target || to.elementType === "startEvent" || from.elementType === "endEvent")
    return false
  if (!except && flows(root).length >= 80) return false
  const links = outgoing(root, source).filter((f) => f.flowId !== except)
  return !links.some((f) => f.targetRef === target) && links.length < capacity(from)
}
export function capacity(el) {
  return el.elementType === "endEvent"
    ? 0
    : el.elementType === "exclusiveGateway"
      ? 2
      : el.elementType === "parallelGateway"
        ? stepLimit
        : 1
}
export function arrange(root) {
  const nodes = elements(root).map((e) => ({ id: e.elementId }))
  const edges = flows(root).map((f) => ({ source: f.sourceRef, target: f.targetRef }))
  const layout = computeAutoLayout(nodes, edges, "bpmn")
  const layers = [...new Set([...layout.values()].map((point) => point.x))].sort((a, b) => a - b)
  const positions = layers.flatMap((x, index) => {
    const row = elements(root)
      .filter((e) => layout.get(e.elementId).x === x)
      .sort((a, b) => layout.get(a.elementId).y - layout.get(b.elementId).y)
    return row.map((e, i) => ({
      nodeId: e.elementId,
      x: Math.round((i - (row.length - 1) / 2) * 210) + (taskTypes.includes(e.elementType) ? 0 : 58),
      y: index * 122,
    }))
  })
  return { ...root, layout: positions }
}
export function canvasFor(root, catalog) {
  const graph = buildBpmnCanvas(resolveScope(root, []), catalog, root.layout)
  for (const node of graph.nodes) {
    if (node.data.element.elementType === "intermediateCatchEvent") {
      const el = node.data.element
      node.data = {
        ...node.data,
        element: { ...el, name: (el.name || "Wait") + " · " + el.duration.replace(/^PT?/, "").toLowerCase() },
      }
    }
  }
  for (const edge of graph.edges) {
    edge.sourceHandle = "flow"
    if (edge.label) edge.label = edge.label === "approved" ? "Yes" : "No"
  }
  return graph
}
export function matchesInput(type, value) {
  return type === "Int"
    ? Number.isSafeInteger(value)
    : typeof value === (type === "String" ? "string" : "boolean")
}
export function taskBindings(root, items) {
  const bindings = Object.create(null)
  for (const el of elements(root).filter((e) => taskTypes.includes(e.elementType))) {
    const child = stepsOf(root).find((a) => a.nodeId === el.childNodeId)
    const item = items.get(child?.activityVersionId)
    if (!item?.simulated) throw Error("Choose a simulated activity for " + (el.name || el.elementId) + ".")
    const input = (key, type) => {
      const v = inputOf(child, key)?.value
      if (!matchesInput(type, v)) throw Error("Check " + key + " in " + el.name + ".")
      return v
    }
    const args = item.ports.parameters.map(({ name, shape }) =>
      shape.fields
        ? Object.fromEntries(
            Object.entries(shape.fields).map(([field, t]) => [field, input(name + "." + field, t)]),
          )
        : input(name, shape.type),
    )
    bindings[el.elementId] = { name: item.name, args }
  }
  return bindings
}

export function takenFlows(root, frame) {
  const visited = new Set(frame?.route)
  return new Set(
    flows(root)
      .filter(
        (f) =>
          visited.has(f.sourceRef) &&
          visited.has(f.targetRef) &&
          (!f.conditionOutcome || frame?.approved === true) &&
          (!f.isDefault || frame?.approved === false),
      )
      .map((f) => f.flowId),
  )
}
