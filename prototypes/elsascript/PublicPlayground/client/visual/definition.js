import {
  createActivityNode,
  resolveScope,
  updateScopeActivities,
  sequenceStructureKind,
} from "@workflows/workflow-model/workflowAdapter"

import { arrange, connect, emptyFlow, isFlow, portsFor, restoreFlow } from "./flowchart"

const comparison = {
  module: "Logic",
  name: "atLeast",
  documentation: "Follow True when the value meets or exceeds the threshold.",
  ports: {
    parameters: ["value", "threshold"].map((name) => ({ name, shape: { type: "Int" } })),
    result: { type: "Bool" },
  },
}
const defaults = {
  threshold: 10,
  title: "Approve order P-102",
  assignee: "manager",
  part: "motor",
  units: 4,
  express: false,
  order: "P-102",
  channel: "orders",
  text: "Order received",
  id: "ada",
  to: "team@example.org",
  subject: "Order update",
  supplier: "West",
  key: "status",
  value: "Received",
  duration: "1d",
}
const icons = {
  Logic: "GitBranch",
  HumanTasks: "Activity",
  Clock: "Timer",
  Plant: "Boxes",
  Records: "Database",
  Messages: "Mail",
  Shipping: "Zap",
  Customers: "Activity",
  ElsaScript: "Braces",
}
export const stepLimit = 40
const sequence = {
  activityVersionId: "Playground.Sequence",
  activityTypeKey: "Playground.Sequence",
  displayName: "Sequence",
  inputs: [],
}
const duration = {
  name: "delay",
  module: "Clock",
  documentation: "Advance virtual time without waiting in real time.",
  ports: { parameters: [{ name: "duration", shape: { type: "Duration" } }], result: { type: "Unit" } },
}

export const titleFor = (name) =>
  name.replace(/([a-z])([A-Z])/g, "$1 $2").replace(/^./, (c) => c.toUpperCase())
export function catalogFor(library, exports, flow = false) {
  return [
    ...exports.map((x) => ({ ...x, module: "ElsaScript", documentation: "Exported by the current script." })),
    ...(flow ? [comparison] : []),
    ...library.filter((x) => x.simulated),
    duration,
  ].map((item) => {
    const { module, name, ports } = item
    const id = module + "." + name
    const inputs = ports.parameters.flatMap(({ name, shape }) =>
      shape.fields
        ? Object.entries(shape.fields).map(([field, type]) => ({
            name: field,
            type,
            referenceKey: name + "." + field,
          }))
        : [{ name, type: shape.type, referenceKey: name }],
    )
    return {
      ...item,
      inputs,
      outputs: flow
        ? portsFor({ ...item, activityVersionId: id }).map((name) => ({ name, type: "outcome" }))
        : [],
      activityVersionId: id,
      activityTypeKey: id,
      category: module,
      iconName: icons[module],
      displayName: module === "ElsaScript" ? name : titleFor(name),
      supported: inputs.every((i) => ["Int", "String", "Bool", "Duration"].includes(i.type)),
    }
  })
}

export const literal = (value) => ({ expressionType: "Literal", value })
export const reference = (nodeId, field = "") => ({
  expressionType: "PlaygroundResult",
  value: { nodeId, field },
})
export const stepsOf = (root) => resolveScope(root, []).slot.activities
export const replaceSteps = (root, steps) => updateScopeActivities(root, [], steps)
export const emptyRoot = () => createActivityNode(sequence, "root")
export const inputOf = (step, key) => step.inputs.find((i) => i.referenceKey === key)?.value
export function newStep(item) {
  const node = createActivityNode(item, crypto.randomUUID())
  node.inputs = item.inputs.map(({ referenceKey, name, type }) => {
    const preset = Object.hasOwn(defaults, name) ? defaults[name] : null
    const fallback = { String: "", Bool: false, Int: 1, Duration: "1h" }[type]
    return { referenceKey, value: literal(typeof preset === typeof fallback ? preset : fallback) }
  })
  return node
}
export function starter(catalog) {
  const approval = newStep(catalog.find((c) => c.name === "requestApproval" && c.module === "HumanTasks"))
  const notify = newStep(catalog.find((c) => c.name === "postMessage" && c.module === "Messages"))
  notify.inputs.find((i) => i.referenceKey === "message.text").value = reference(approval.nodeId, "action")
  return replaceSteps(emptyRoot(), [approval, notify])
}
export function approvalFlow(catalog) {
  const make = (id) => newStep(catalog.find((c) => c.activityVersionId === id))
  const approval = make("HumanTasks.requestApproval"),
    ship = make("Shipping.shipOrder")
  const reject = make("Messages.sendEmail"),
    notify = make("Messages.postMessage")
  reject.inputs.find((i) => i.referenceKey === "email.subject").value = literal("Order declined")
  notify.inputs.find((i) => i.referenceKey === "message.text").value = reference(ship.nodeId)
  let root = replaceSteps(emptyFlow(), [approval, ship, reject, notify])
  root = connect(root, approval.nodeId, "Approve", ship.nodeId)
  root = connect(root, approval.nodeId, "Reject", reject.nodeId)
  return arrange(connect(root, ship.nodeId, "Done", notify.nodeId))
}
export function optionsFor(steps, items, type) {
  return steps.flatMap((step, index) => {
    if (!step) return []
    const item = items.get(step.activityVersionId)
    if (!item) return []
    const result = item.ports.result
    return Object.entries(result.fields ?? { "": result.type })
      .filter(([, t]) => t === type)
      .map(([field]) => ({
        key: step.nodeId + "." + field,
        binding: reference(step.nodeId, field),
        label: index + 1 + ". " + item.displayName + (field ? " · " + field : ""),
        expression: "step" + (index + 1) + (field ? "." + field : ""),
      }))
  })
}

// The browser definition references the simulation catalog. It is not a Studio publication artifact.
const format = "elsa-playground/sequence-1",
  graphFormat = "elsa-playground/flowchart-1"
export const usesScript = (root) => stepsOf(root).some((n) => n.activityVersionId.startsWith("ElsaScript."))
export const snapshot = (root, source) =>
  JSON.stringify(
    {
      format: isFlow(root) ? graphFormat : format,
      rootActivity: root,
      script: usesScript(root) ? source : "",
    },
    null,
    2,
  )
export function readSnapshot(text) {
  if (text.length > 100000) throw Error("The draft is too large.")
  const { format: version, rootActivity, script } = JSON.parse(text)
  const steps = rootActivity?.structure?.payload?.activities
  if (
    !(
      (version === format && rootActivity?.structure?.kind === sequenceStructureKind) ||
      (version === graphFormat && isFlow(rootActivity))
    ) ||
    !Array.isArray(steps) ||
    steps.length > stepLimit ||
    typeof script !== "string" ||
    script.length > 12000
  )
    throw Error("Choose a playground sequence or flowchart file.")
  const ids = new Set(["root"])
  const cleaned = steps.map((s) => {
    if (
      typeof s?.nodeId !== "string" ||
      !/^[a-z0-9-]{1,64}$/i.test(s.nodeId) ||
      ids.has(s.nodeId) ||
      typeof s.activityVersionId !== "string" ||
      !Array.isArray(s.inputs) ||
      s.inputs.length > 64
    )
      throw Error("Invalid activity in this draft.")
    ids.add(s.nodeId)
    const inputs = s.inputs.map(({ referenceKey, value }) => {
      if (typeof referenceKey !== "string") throw Error("Invalid input name.")
      const v = value?.value
      if (value?.expressionType === "Literal" && ["boolean", "string", "number"].includes(typeof v))
        return { referenceKey, value: literal(v) }
      if (
        value?.expressionType === "PlaygroundResult" &&
        typeof v?.nodeId === "string" &&
        typeof v.field === "string"
      )
        return { referenceKey, value: reference(v.nodeId, v.field) }
      throw Error("Unsupported input in this draft.")
    })
    return { nodeId: s.nodeId, activityVersionId: s.activityVersionId, inputs, outputs: [], structure: null }
  })
  const root =
    version === graphFormat
      ? restoreFlow(cleaned, rootActivity.structure.payload, rootActivity.layout)
      : replaceSteps(emptyRoot(), cleaned)
  if (usesScript(root) !== !!script) throw Error("A scripted workflow must include its source.")
  return { root, script }
}
