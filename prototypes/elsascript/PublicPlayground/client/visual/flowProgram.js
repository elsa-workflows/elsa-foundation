import { portsFor } from "./flowchart"

// One checked workflow, one simulation and one block per card, even across joins and loops.
// Definite assignment is checked separately by providers() before a result can be bound.
const visitLimit = 64
function initial(type) {
  const values = new Map([
    ["String", '""'],
    ["Int", "0"],
    ["Bool", "false"],
    ["Duration", "0s"],
  ])
  if (!values.has(type))
    throw Error("The flowchart cannot store a " + type + " result. Use a scalar or a flat record.")
  return values.get(type)
}
export function flowProgram({ start, routes }, steps, items, calls) {
  const body = ["let next = " + start, 'let path = ""', "let visits = 0"]
  const outputs = []
  const locations = new Map()
  const cards = steps.map((s) => items.get(s.activityVersionId))
  cards.forEach((card, i) => {
    const shape = card.ports.result
    if (shape.type === "Unit") return
    const value = shape.fields
      ? "{ " +
        Object.entries(shape.fields)
          .map(([field, type]) => field + ": " + initial(type))
          .join(", ") +
        " }"
      : initial(shape.type)
    outputs.push("step" + (i + 1))
    body.push("let step" + (i + 1) + ": " + shape.type + " = " + value)
  })
  body.push("while (next > 0 && visits < " + visitLimit + ") {", "visits = visits + 1")
  calls.forEach((call, i) => {
    const id = i + 1,
      name = "step" + id,
      card = cards[i]
    body.push("if (next == " + id + ") {")
    locations.set(body.length, steps[i].nodeId)
    body.push((card.ports.result.type === "Unit" ? "" : name + " = ") + call)
    function advance(target, choice) {
      return ['path = path + "' + id + "." + choice + ',"', "next = " + target]
    }
    const [yes = 0, no] = routes[i]
    if (no !== undefined) {
      const test =
        card.activityVersionId === "HumanTasks.requestApproval" ? name + '.action == "Approve"' : name
      body.push("if (" + test + ") {", ...advance(yes, 0), "} else {", ...advance(no, 1), "}")
    } else body.push(...advance(yes, 0))
    body.push("continue", "}")
  })
  body.push("}", "return { " + ["path", "next", ...outputs].join(", ") + " }")
  function finish(reply) {
    if (!reply.passed) return reply
    const { path, next, ...values } = reply.result
    const visits = path
      .split(",")
      .filter(Boolean)
      .map((entry) => entry.split(".").map(Number))
    const visited = visits.map(([id]) => id)
    const taken = visits.map(([id, choice]) => steps[id - 1].nodeId + "." + portsFor(cards[id - 1])[choice])
    const last = visited.findLast((id) => Object.hasOwn(values, "step" + id))
    return {
      ...reply,
      passed: next === 0,
      error: next === 0 ? null : "Stopped the loop after " + visitLimit + " steps. Check the exit condition.",
      taken,
      route: visited.map((id) => steps[id - 1].nodeId),
      result: values["step" + last],
    }
  }
  return { body, locations, finish }
}
