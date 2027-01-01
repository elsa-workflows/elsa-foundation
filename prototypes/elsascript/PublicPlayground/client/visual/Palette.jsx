import React, { useState } from "react"
import {
  Braces,
  Boxes,
  Clock3,
  Database,
  Mail,
  Package,
  Plus,
  Search,
  UserRound,
  Workflow,
} from "lucide-react"
import { activityDragDataType } from "@workflows/editor/constants"

const icons = {
  ElsaScript: Braces,
  HumanTasks: UserRound,
  Plant: Boxes,
  Customers: UserRound,
  Messages: Mail,
  Shipping: Package,
  Records: Database,
  Clock: Clock3,
}

export function Palette({ catalog, insert, showExample, hasExports }) {
  const [query, filter] = useState("")
  const visible = catalog.filter((i) =>
    (i.displayName + " " + i.name + " " + i.module).toLowerCase().includes(query.toLowerCase().trim()),
  )
  return (
    <section className="panel visual-palette">
      <div className="bar">
        <Workflow />
        Activities
      </div>
      <label className="visual-search">
        <Search size={16} />
        <input
          aria-label="Find activity"
          placeholder="Find activity…"
          value={query}
          onChange={(e) => filter(e.target.value)}
        />
      </label>
      <div className="visual-list">
        {!hasExports && !query && (
          <button className="sample-link" onClick={showExample}>
            <Braces />
            Try a scripted activity
          </button>
        )}
        {visible.map((item, index) => {
          const Icon = icons[item.module] ?? Workflow
          return (
            <React.Fragment key={item.activityVersionId}>
              {visible[index - 1]?.module !== item.module && (
                <h4>{item.module === "HumanTasks" ? "Human tasks" : item.module}</h4>
              )}
              <button
                className="visual-option"
                draggable={item.supported}
                disabled={!item.supported}
                aria-label={"Add " + item.displayName}
                title={
                  item.supported
                    ? item.documentation
                    : "This parameter type is available in script mode only."
                }
                onDragStart={(e) => {
                  e.dataTransfer.effectAllowed = "copy"
                  e.dataTransfer.setData(activityDragDataType, item.activityVersionId)
                }}
                onClick={() => insert(item.activityVersionId)}
              >
                <Icon />
                <span>{item.displayName}</span>
                <Plus />
              </button>
            </React.Fragment>
          )
        })}
        {!visible.length && <p className="muted">No matching activities.</p>}
      </div>
    </section>
  )
}
