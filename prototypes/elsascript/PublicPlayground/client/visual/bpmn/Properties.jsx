import React from "react"
import { SlidersHorizontal, Trash2 } from "lucide-react"
import { Field } from "../Inspector"
import { inputOf, stepsOf, newStep } from "../definition"
import {
  approvalId,
  canLink,
  capacity,
  connect,
  elements,
  swapOutcomes,
  outgoing,
  remove,
  revise,
  shapes,
  taskTypes,
} from "./model"

export function Properties({ root, element, items, change }) {
  const id = element?.elementId
  const child = stepsOf(root).find((s) => s.nodeId === element?.childNodeId)
  const item = items.get(child?.activityVersionId)
  const update = (values, step = child) => change(revise(root, { ...element, ...values }, step), id)
  const links = outgoing(root, id)
  const kind = element?.elementType
  const decision = kind === "exclusiveGateway"
  const choices = [...items.values()].filter(
    (i) => i.simulated && (kind === "userTask") === (i.activityVersionId === approvalId),
  )
  return (
    <section className="panel visual-properties">
      <div className="bar">
        <SlidersHorizontal />
        Properties
      </div>
      <div className="visual-pad">
        {!element ? (
          <p>Select a BPMN element to edit it.</p>
        ) : (
          <>
            <h3>{shapes.get(kind)}</h3>
            <label className="visual-field">
              Name
              <input value={element.name} onChange={(e) => update({ name: e.target.value })} />
            </label>
            {kind === "intermediateCatchEvent" && (
              <label className="visual-field">
                Timer duration
                <input
                  aria-label="Timer duration"
                  value={element.duration}
                  onChange={(e) => update({ duration: e.target.value })}
                />
                <small>PT2H for two hours or P1D for one day</small>
              </label>
            )}
            {taskTypes.includes(kind) && (
              <>
                <label className="visual-field">
                  Simulated activity
                  <select
                    aria-label="Simulated activity"
                    value={item?.activityVersionId ?? ""}
                    onChange={(e) => update({}, newStep(items.get(e.target.value)))}
                  >
                    <option disabled value="">
                      Choose an activity
                    </option>
                    {choices.map((i) => (
                      <option key={i.activityVersionId} value={i.activityVersionId}>
                        {i.displayName}
                      </option>
                    ))}
                  </select>
                </label>
                {item?.inputs.map((field) => (
                  <Field
                    key={field.referenceKey}
                    field={field}
                    options={[]}
                    binding={inputOf(child, field.referenceKey)}
                    change={(value) =>
                      update(
                        {},
                        {
                          ...child,
                          inputs: child.inputs.map((input) =>
                            input.referenceKey === field.referenceKey ? { ...input, value } : input,
                          ),
                        },
                      )
                    }
                  />
                ))}
              </>
            )}
            {kind !== "endEvent" && (
              <section className="routing">
                {capacity(element) > 0 && <h3>Sequence flows</h3>}
                {kind === "parallelGateway" && (
                  <p>Wait for every incoming path, then start every outgoing path.</p>
                )}
                {decision && <p>The approval follows Approved. Rejection takes the default path.</p>}
                {[...links, ...(links.length < capacity(element) ? [null] : [])].map((link, index) => {
                  const label = decision
                    ? (link ? link.isDefault : links.some((f) => !f.isDefault))
                      ? "Default"
                      : "Approved"
                    : link
                      ? "Next " + (index + 1)
                      : "Connect to"
                  return (
                    <label className="visual-field" key={link?.flowId ?? "add"}>
                      {label}
                      <select
                        aria-label={label + " destination"}
                        value={link?.targetRef ?? ""}
                        onChange={(e) => change(connect(root, id, e.target.value, link?.flowId), id)}
                      >
                        <option value="">{link ? "Remove connection" : "Choose next element"}</option>
                        {elements(root).map(
                          (target, i) =>
                            canLink(root, id, target.elementId, link?.flowId) && (
                              <option key={target.elementId} value={target.elementId}>
                                {i + 1}. {target.name || shapes.get(target.elementType)}
                              </option>
                            ),
                        )}
                      </select>
                    </label>
                  )
                })}
                {decision && links.length === 2 && (
                  <button className="outline" onClick={() => change(swapOutcomes(root, id), id)}>
                    Swap outcomes
                  </button>
                )}
              </section>
            )}
            <div className="routing">
              <div>
                <button onClick={() => change(remove(root, element), null)}>
                  <Trash2 />
                  Delete element
                </button>
              </div>
            </div>
          </>
        )}
      </div>
    </section>
  )
}
