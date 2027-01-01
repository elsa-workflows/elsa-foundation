import { elements, flows, outgoing, taskBindings, capacity } from "./model"

// Keep the browser profile finite and make ambiguous routing visible before the first task runs.
export function planBpmn(root, items, source) {
  const nodes = elements(root),
    edges = flows(root)
  if (edges.length > 80) throw Error("Use up to 80 sequence flows.")
  const starts = nodes.filter((e) => e.elementType === "startEvent")
  if (starts.length !== 1) throw Error("Use one start event.")
  if (!nodes.some((e) => e.elementType === "endEvent")) throw Error("Add an end event.")
  const approval = nodes.filter((n) => n.elementType === "userTask")
  const seen = new Set(),
    pending = new Set()
  function walk(id) {
    if (pending.has(id)) throw Error("BPMN loops are outside this preview. Remove the return path.")
    if (seen.has(id)) return
    pending.add(id)
    for (const f of outgoing(root, id)) walk(f.targetRef)
    pending.delete(id)
    seen.add(id)
  }
  walk(starts[0].elementId)
  for (const el of nodes) {
    const id = el.elementId,
      name = el.name || id,
      links = outgoing(root, id)
    if (!seen.has(id)) throw Error("Connect " + name + " to the start path.")
    const incoming = edges.filter((f) => f.targetRef === id)
    if (el.elementType === "startEvent" && incoming.length)
      throw Error("A start event cannot have incoming flows.")
    if (links.length > capacity(el) || (!links.length && capacity(el)))
      throw Error("Check outgoing flows on " + name + ".")
    if (el.elementType === "exclusiveGateway" && links.length === 2) {
      if (approval.length !== 1) throw Error("Use one approval task for an exclusive decision.")
      const visited = new Set()
      function bypass(node) {
        if (node === approval[0].elementId || visited.has(node)) return false
        visited.add(node)
        return node === id || outgoing(root, node).some((f) => bypass(f.targetRef))
      }
      if (bypass(starts[0].elementId))
        throw Error("Place the approval before " + name + " on every incoming path.")
      if (!links.some((f) => f.isDefault) || !links.some((f) => f.conditionOutcome === "approved"))
        throw Error("Choose an approved path and a default path.")
    } else if (links.some((f) => f.isDefault || f.conditionOutcome))
      throw Error("Connect both outcomes of " + name + ".")
    if (el.elementType === "intermediateCatchEvent" && !validDuration(el.duration))
      throw Error("Enter a positive duration such as PT2H, PT30M or P1D.")
  }
  const inputs = taskBindings(root, items)
  if (JSON.stringify(inputs).length > 40000 || source.length > 200000)
    throw Error("Shorten the BPMN process or its inputs.")
  return { source, inputs }
}
export function validDuration(text) {
  return /^(P[1-9]\d{0,3}D|PT[1-9]\d{0,5}[HMS])$/.test(text)
}
