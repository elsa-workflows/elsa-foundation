import { flowProgram } from "./flowProgram"
import { isFlow, providers, routesFor } from "./flowchart"
import { inputOf, optionsFor, stepsOf, usesScript } from "./definition"

// Generate only checked catalog calls, previous results and escaped literals. The document
// itself never supplies identifiers, expressions, imports or raw code for the generated body.
function expression(value, type, available) {
  if (value?.expressionType === "PlaygroundResult") {
    const option = available.find((x) => x.key === value.value.nodeId + "." + value.value.field)
    if (!option) throw Error("Choose a matching result from an earlier step or enter a value.")
    return option.expression
  }
  const v = value?.value
  if (type === "Duration" && typeof v === "string" && /^\d+(ms|s|m|h|d)$/.test(v)) return v
  if (
    (type === "String" && typeof v === "string") ||
    (type === "Bool" && typeof v === "boolean") ||
    (type === "Int" && Number.isSafeInteger(v))
  )
    return JSON.stringify(v)
  throw Error(type === "Duration" ? "Enter a duration such as 30s or 2d." : "Enter a valid " + type + ".")
}

export function compile(root, items, script) {
  const steps = stepsOf(root)
  if (!steps.length) throw Error("Add an activity to start your workflow.")
  const library = usesScript(root) ? script : ""
  const imports = new Map(),
    statements = []
  let output
  const flow = isFlow(root) ? routesFor(root, steps, items) : null
  for (const [index, step] of steps.entries()) {
    const item = items.get(step.activityVersionId)
    const prefix = "Step " + (index + 1) + " · "
    if (!item) throw Error(prefix + "Missing activity. Check the current script and its exports.")
    if (!item.supported) throw Error(prefix + "This input type needs the script editor.")
    if (step.inputs.length !== item.inputs.length)
      throw Error(prefix + "The signature changed. Add the activity again.")
    const earlier = providers(root, steps, index)
    const parameters = item.ports.parameters.map(({ name, shape }) => {
      function bind(key, type) {
        try {
          return expression(inputOf(step, key), type, optionsFor(earlier, items, type))
        } catch (e) {
          throw Error(prefix + key + " · " + e.message)
        }
      }
      return shape.fields
        ? "{ " +
            Object.entries(shape.fields)
              .map(([field, type]) => field + ": " + bind(name + "." + field, type))
              .join(", ") +
            " }"
        : bind(name, shape.type)
    })
    if (item.activityVersionId === "Logic.atLeast") {
      statements.push(parameters[0] + " >= " + parameters[1])
      continue
    }
    let name = item.name
    if (item.module !== "ElsaScript" && item.module !== "Clock") {
      let alias = name
      while (library.includes(alias)) alias = "visual_" + alias
      imports.set(
        name,
        "import { " + name + (alias !== name ? " as " + alias : "") + ' } from "' + item.module + '"',
      )
      name = alias
    }
    const call = name + "(" + parameters.join(", ") + ")"
    if (flow || item.ports.result.type === "Unit") statements.push(call)
    else {
      output = "step" + (index + 1)
      statements.push("const " + output + " = " + call)
    }
  }
  const lines = [...imports.values(), library, "workflow PlaygroundVisual() {"]
  const firstLine = lines.join("\n").split("\n").length + 1
  const program = flow ? flowProgram(flow, steps, items, statements) : null
  const body = program?.body ?? [...statements, output ? "return " + output : ""]
  const source = [...lines, ...body, "}"].join("\n")
  if (source.length > 12000) throw Error("Shorten the workflow or the attached script.")
  return {
    source,
    finish: program?.finish,
    nodeFor: (line) => (program ? program.locations.get(line - firstLine) : steps[line - firstLine]?.nodeId),
    scriptLine: (line) => line - imports.size,
  }
}
