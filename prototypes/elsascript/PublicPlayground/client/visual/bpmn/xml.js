import { newStep, stepsOf, stepLimit, literal } from "../definition"
import {
  matchesInput,
  approvalId,
  arrange,
  emptyProcess,
  elements,
  flows,
  patch,
  shapes,
  taskTypes,
} from "./model"

const model = "http://www.omg.org/spec/BPMN/20100524/MODEL"
const di = "http://www.omg.org/spec/BPMN/20100524/DI"
const bounds = "http://www.omg.org/spec/DD/20100524/DC"
const waypoints = "http://www.omg.org/spec/DD/20100524/DI"
const host = "urn:elsa:playground:simulation:1"
const xmlns = "http://www.w3.org/2000/xmlns/"
const xsi = "http://www.w3.org/2001/XMLSchema-instance"
const children = (parent, name, ns = model) =>
  Array.from(parent.children).filter((e) => e.namespaceURI === ns && e.localName === name)
const attr = (e, key) => e.getAttribute(key) ?? ""
function check(node, names, attributes = []) {
  for (const child of node.children) {
    if (child.namespaceURI === model && names.includes(child.localName)) continue
    if (node.localName === "definitions" && child.namespaceURI === di && child.localName === "BPMNDiagram")
      continue
    throw Error("Unsupported BPMN element <" + child.nodeName + ">. Your current draft is unchanged.")
  }
  for (const a of node.attributes) {
    if (a.namespaceURI === xmlns || (!a.namespaceURI && attributes.includes(a.name))) continue
    if (
      a.namespaceURI === host &&
      taskTypes.includes(node.localName) &&
      ["activity", "inputs"].includes(a.localName)
    )
      continue
    if (node.localName === "conditionExpression" && a.namespaceURI === xsi && a.localName === "type") continue
    throw Error("Unsupported BPMN attribute " + a.name + " on " + node.localName + ".")
  }
}
function readChild(node, items) {
  const key = node.getAttributeNS(host, "activity") ?? (node.localName === "userTask" ? approvalId : null)
  if (!key) {
    if (node.hasAttributeNS(host, "inputs")) throw Error("Missing simulated activity on " + node.id + ".")
    return
  }
  const item = items.get(key)
  if (!item?.simulated || (key === approvalId) !== (node.localName === "userTask"))
    throw Error("Unsupported simulation binding for " + node.id + ".")
  const result = newStep(item)
  const raw = node.getAttributeNS(host, "inputs")
  if (raw !== null) {
    const inputs = JSON.parse(raw)
    if (!inputs || Object.keys(inputs).length !== item.inputs.length)
      throw Error("Check the inputs on " + node.id + ".")
    result.inputs = item.inputs.map(({ referenceKey, type }) => {
      const v = inputs[referenceKey]
      if (!matchesInput(type, v) && !(type === "Int" && v === ""))
        throw Error("Invalid " + referenceKey + " on " + node.id + ".")
      return { referenceKey, value: literal(v) }
    })
  } else if (key === approvalId && attr(node, "name"))
    result.inputs.find((i) => i.referenceKey === "task.title").value = literal(attr(node, "name"))
  return result
}
function layoutFor(doc, root) {
  const records = new Map()
  for (const shape of doc.getElementsByTagNameNS(di, "BPMNShape")) {
    const nodeId = attr(shape, "bpmnElement"),
      box = children(shape, "Bounds", bounds)[0]
    if (!box) continue
    const x = Number(attr(box, "x")),
      y = Number(attr(box, "y"))
    if (records.has(nodeId) || ![x, y].every((v) => Number.isFinite(v) && Math.abs(v) < 100000))
      throw Error("Invalid BPMN diagram coordinates.")
    records.set(nodeId, { nodeId, x, y })
  }
  return arrange(root).layout.map((p) => records.get(p.nodeId) ?? p)
}
export function readXml(text, items) {
  if (text.length > 200000 || /<!DOCTYPE|<!ENTITY/i.test(text))
    throw Error("Use a BPMN file under 200,000 characters without a DTD or entities.")
  const doc = new DOMParser().parseFromString(text, "application/xml")
  const top = doc.documentElement
  if (top.namespaceURI !== model || top.localName !== "definitions" || doc.querySelector("parsererror"))
    throw Error("Choose a well-formed BPMN 2.0 XML file.")
  check(top, ["process"], ["id", "name", "targetNamespace", "exporter", "exporterVersion"])
  const processes = children(top, "process")
  if (processes.length !== 1 || children(top, "BPMNDiagram", di).length > 1)
    throw Error("Choose a single process with at most one diagram.")
  const process = processes[0]
  check(process, [...shapes.keys(), "sequenceFlow"], ["id", "name", "isExecutable", "processType"])
  const sources = new Map()
  for (const e of [process, ...process.children]) {
    if (!/^[A-Za-z_][A-Za-z0-9._-]{0,127}$/.test(e.id) || sources.has(e.id))
      throw Error("Use a unique BPMN ID on each element and flow.")
    sources.set(e.id, e)
  }
  if (process.children.length > stepLimit + 80) throw Error("Use up to 40 elements and 80 sequence flows.")
  const nodes = [],
    activities = [],
    sequenceFlows = []
  for (const e of process.children) {
    if (e.localName === "sequenceFlow") continue
    const elementType = e.localName
    const timer = elementType === "intermediateCatchEvent"
    check(
      e,
      ["incoming", "outgoing", ...(timer ? ["timerEventDefinition"] : [])],
      [
        "id",
        "name",
        ...(elementType === "exclusiveGateway" ? ["default"] : []),
        ...(elementType.endsWith("Gateway") ? ["gatewayDirection"] : []),
      ],
    )
    const element = { elementId: e.id, elementType, name: attr(e, "name") }
    if (timer) {
      const definitions = children(e, "timerEventDefinition")
      if (definitions.length !== 1 || children(definitions[0], "timeDuration").length !== 1)
        throw Error("Only duration timers are supported.")
      check(definitions[0], ["timeDuration"], ["id"])
      const duration = children(definitions[0], "timeDuration")[0]
      check(duration, [], ["id"])
      element.duration = duration.textContent.trim()
    }
    if (taskTypes.includes(elementType)) {
      const child = readChild(e, items)
      if (child) {
        element.childNodeId = child.nodeId
        activities.push(child)
      }
    }
    nodes.push(element)
  }
  const byId = new Map(nodes.map((n) => [n.elementId, n]))
  if (nodes.length > stepLimit || children(process, "sequenceFlow").length > 80)
    throw Error("Use up to 40 elements and 80 sequence flows.")
  for (const f of children(process, "sequenceFlow")) {
    check(f, ["conditionExpression"], ["id", "name", "sourceRef", "targetRef"])
    const sourceRef = attr(f, "sourceRef"),
      targetRef = attr(f, "targetRef")
    if (!byId.has(sourceRef) || !byId.has(targetRef) || sourceRef === targetRef)
      throw Error("Invalid endpoints on flow " + f.id + ".")
    const isDefault = attr(sources.get(sourceRef), "default") === f.id
    const expressions = children(f, "conditionExpression")
    if (expressions.length) {
      check(expressions[0], [], ["id"])
      if (
        expressions.length !== 1 ||
        expressions[0].textContent.trim() !== "approved" ||
        isDefault ||
        byId.get(sourceRef).elementType !== "exclusiveGateway"
      )
        throw Error(
          "Unsupported condition on " + f.id + ". This preview supports approved and a default path.",
        )
    }
    sequenceFlows.push({
      flowId: f.id,
      name: attr(f, "name"),
      sourceRef,
      targetRef,
      isDefault,
      conditionOutcome: expressions.length ? "approved" : undefined,
    })
  }
  for (const e of process.children) {
    if (attr(e, "default") && !sequenceFlows.some((f) => f.sourceRef === e.id && f.isDefault))
      throw Error("Invalid default flow on " + e.id + ".")
    for (const [tag, key] of [
      ["incoming", "targetRef"],
      ["outgoing", "sourceRef"],
    ]) {
      for (const ref of children(e, tag))
        if (!sequenceFlows.some((f) => f.flowId === ref.textContent.trim() && f[key] === e.id))
          throw Error("Inconsistent " + tag + " flow on " + e.id + ".")
    }
  }
  const root = patch(emptyProcess(), { elements: nodes, activities, sequenceFlows })
  return { ...root, processId: process.id, processName: attr(process, "name"), layout: layoutFor(doc, root) }
}

// Build a fresh document from the supported subset. Never embed raw imported markup or execute expressions.
export function writeXml(root) {
  const doc = document.implementation.createDocument(model, "bpmn:definitions")
  const top = doc.documentElement
  for (const [prefix, ns] of Object.entries({
    bpmn: model,
    bpmndi: di,
    dc: bounds,
    di: waypoints,
    elsa: host,
    xsi,
  }))
    top.setAttributeNS(xmlns, "xmlns:" + prefix, ns)
  top.setAttribute("targetNamespace", host)
  function add(parent, name, attributes = {}, ns = model) {
    const node = doc.createElementNS(ns, ns === model ? "bpmn:" + name : name)
    for (const [k, v] of Object.entries(attributes))
      if (v !== undefined && v !== "") node.setAttribute(k, String(v))
    parent.appendChild(node)
    return node
  }
  const process = add(top, "process", { id: root.processId, name: root.processName, isExecutable: "true" })
  const diagram = add(top, "bpmndi:BPMNDiagram", {}, di)
  const plane = add(diagram, "bpmndi:BPMNPlane", { bpmnElement: root.processId }, di)
  const centers = new Map()
  for (const el of elements(root)) {
    const id = el.elementId,
      edges = flows(root)
    const node = add(process, el.elementType, {
      id,
      name: el.name,
      default: edges.find((f) => f.sourceRef === id && f.isDefault)?.flowId,
    })
    const step = stepsOf(root).find((s) => s.nodeId === el.childNodeId)
    if (step) {
      node.setAttributeNS(host, "elsa:activity", step.activityVersionId)
      node.setAttributeNS(
        host,
        "elsa:inputs",
        JSON.stringify(Object.fromEntries(step.inputs.map((i) => [i.referenceKey, i.value.value]))),
      )
    }
    for (const f of edges.filter((f) => f.targetRef === id)) add(node, "incoming").textContent = f.flowId
    for (const f of edges.filter((f) => f.sourceRef === id)) add(node, "outgoing").textContent = f.flowId
    if (el.duration !== undefined)
      add(add(node, "timerEventDefinition"), "timeDuration").textContent = el.duration
    const { x, y } = root.layout.find((p) => p.nodeId === id)
    const [width, height] = taskTypes.includes(el.elementType)
      ? [156, 60]
      : el.elementType.endsWith("Gateway")
        ? [48, 48]
        : [36, 36]
    centers.set(id, { x: x + width / 2, y: y + height / 2 })
    add(add(plane, "bpmndi:BPMNShape", { bpmnElement: id }, di), "dc:Bounds", { x, y, width, height }, bounds)
  }
  for (const f of flows(root)) {
    const node = add(process, "sequenceFlow", {
      id: f.flowId,
      name: f.name,
      sourceRef: f.sourceRef,
      targetRef: f.targetRef,
    })
    if (f.conditionOutcome) {
      const expression = add(node, "conditionExpression")
      expression.setAttributeNS(xsi, "xsi:type", "bpmn:tFormalExpression")
      expression.textContent = f.conditionOutcome
    }
    const edge = add(plane, "bpmndi:BPMNEdge", { bpmnElement: f.flowId }, di)
    for (const id of [f.sourceRef, f.targetRef]) add(edge, "di:waypoint", centers.get(id), waypoints)
  }
  // Format structural elements only. Leave condition and duration text unchanged.
  function indent(element, level) {
    if (!element.children.length) return
    const pad = "  ".repeat(level)
    for (const child of Array.from(element.children)) {
      element.insertBefore(doc.createTextNode("\n" + pad + "  "), child)
      indent(child, level + 1)
    }
    element.appendChild(doc.createTextNode("\n" + pad))
  }
  indent(top, 0)
  return new XMLSerializer().serializeToString(doc)
}
