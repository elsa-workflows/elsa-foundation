import React from "react"
import { Braces, ChevronRight, SlidersHorizontal } from "lucide-react"
import { inputOf, literal, optionsFor, titleFor } from "./definition"

export function Field({ field, binding, options, change }) {
  const { name, type } = field,
    label = titleFor(name)
  const linked = binding?.expressionType === "PlaygroundResult"
  const value = binding?.value
  const key = linked ? value.nodeId + "." + value.field : ""
  const missing = linked && !options.some((o) => o.key === key)
  return (
    <div className="visual-field">
      <div>
        <b>{label}</b>
        <small>{type}</small>
      </div>
      {(linked || options.length > 0) && (
        <select
          aria-label={label + " source"}
          value={key}
          onChange={(e) =>
            change(
              options.find((o) => o.key === e.target.value)?.binding ??
                literal(type === "Bool" ? false : type === "Int" ? 1 : ""),
            )
          }
        >
          <option value="">Enter a value</option>
          {missing && (
            <option value={key} disabled>
              Missing result
            </option>
          )}
          {options.map((o) => (
            <option key={o.key} value={o.key}>
              {o.label}
            </option>
          ))}
        </select>
      )}
      {!linked &&
        (type === "Bool" ? (
          <select
            aria-label={label}
            value={String(value)}
            onChange={(e) => change(literal(e.target.value === "true"))}
          >
            <option value="true">True</option>
            <option value="false">False</option>
          </select>
        ) : (
          <input
            aria-label={label}
            value={value ?? ""}
            type={type === "Int" ? "number" : "text"}
            placeholder={type === "Duration" ? "e.g. 2h" : undefined}
            onChange={(e) =>
              change(
                literal(type === "Int" && e.target.value !== "" ? e.target.valueAsNumber : e.target.value),
              )
            }
          />
        ))}
    </div>
  )
}

export function Inspector({ item, step, earlier, items, update, editScript, children }) {
  return (
    <section className="panel visual-properties">
      <div className="bar">
        <SlidersHorizontal />
        Properties
      </div>
      <div className="visual-pad">
        {!step ? (
          <p>Select a step to edit its inputs.</p>
        ) : !item ? (
          <p>This activity is unavailable. Check your script or remove the step.</p>
        ) : (
          <>
            <h3>{item.displayName}</h3>
            <p>{item.documentation}</p>
            {item.module === "ElsaScript" && (
              <button className="outline" onClick={() => editScript(item.line)}>
                <Braces />
                Edit activity
                <ChevronRight />
              </button>
            )}
            {item.inputs.map((field) => (
              <Field
                key={field.referenceKey}
                field={field}
                binding={inputOf(step, field.referenceKey)}
                options={optionsFor(earlier, items, field.type)}
                change={(value) =>
                  update({
                    ...step,
                    inputs: [
                      ...step.inputs.filter((i) => i.referenceKey !== field.referenceKey),
                      { referenceKey: field.referenceKey, value },
                    ],
                  })
                }
              />
            ))}
            <div className="visual-type">
              <b>Output</b>
              <code>{item.ports.result.type}</code>
            </div>
            {item.ports.result.type !== "Unit" && <p>Use this result in a matching input on a later step.</p>}
          </>
        )}
        {children}
      </div>
    </section>
  )
}
