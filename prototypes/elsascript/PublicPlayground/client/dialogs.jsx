import React, { useEffect, useRef, useState } from "react"
import { X } from "lucide-react"

export function Modal({ title, close, children }) {
  const ref = useRef(null)
  useEffect(() => {
    ref.current.showModal()
  }, [])
  return (
    <dialog
      ref={ref}
      aria-label={title}
      onCancel={close}
      onClick={(e) => {
        if (e.target === ref.current) close()
      }}
    >
      <div>
        <div className="bar">
          {title}
          <div className="fill" />
          <button aria-label="Close" onClick={close}>
            <X />
          </button>
        </div>
        <div className="inside">{children}</div>
      </div>
    </dialog>
  )
}

export function LibraryList({ items }) {
  const [filter, setFilter] = useState("")
  const options = [
    ...items,
    {
      module: "Clock",
      name: "delay",
      signature: "delay(Duration)",
      documentation: "Advance virtual time. Try delay(2d) or delay(30s).",
    },
  ].filter((x) =>
    (x.name + " " + x.module + " " + x.documentation).toLowerCase().includes(filter.toLowerCase()),
  )
  return (
    <>
      <p>
        Use Ctrl+Space in the editor to insert a call and its import. Simulated activities run locally with
        fresh data on every run.
      </p>
      <input
        aria-label="Search activities"
        type="search"
        placeholder="Search activities and functions"
        value={filter}
        onChange={(e) => setFilter(e.target.value)}
      />
      {!options.length && <p>No matching activities.</p>}
      {options.map((x) => (
        <article key={x.name}>
          <strong>{x.module}</strong> · {x.simulated ? "Simulated" : "Built in"}
          <code>{x.signature}</code>
          {x.documentation}
          {x.module !== "Clock" && (
            <code className="import">
              import &#123; {x.name} &#125; from "{x.module}"
            </code>
          )}
        </article>
      ))}
    </>
  )
}
