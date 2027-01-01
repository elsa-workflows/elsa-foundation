import React, { useRef } from "react"
import { FilePlus2, FolderOpen, Save, Workflow } from "lucide-react"
import { Modal } from "../dialogs"
import { emptyRoot } from "./definition"

export const storageKey = "elsa.playground.visual.v1"

export function DefinitionFiles({ close, reset, example, fail, load }) {
  const file = useRef(null)
  return (
    <Modal title="Visual workflows" close={() => close()}>
      <button className="choice" onClick={() => reset(emptyRoot())}>
        <FilePlus2 />
        New sequence
      </button>
      <button className="choice" onClick={() => example()}>
        <Workflow />
        Order approval example
      </button>
      <button
        className="choice"
        onClick={() => {
          try {
            load(localStorage.getItem(storageKey))
          } catch {
            fail("Browser storage unavailable.")
            close()
          }
        }}
      >
        <Save />
        Open saved draft
      </button>
      <button className="choice" onClick={() => file.current.click()}>
        <FolderOpen />
        Open playground JSON
      </button>
      <input
        hidden
        ref={file}
        type="file"
        accept=".json"
        onChange={async (e) => {
          const f = e.target.files[0]
          if (!f) return
          try {
            if (f.size > 400000) throw Error("The draft is too large.")
            load(await f.text())
          } catch (e) {
            fail(e.message)
            close()
          }
        }}
      />
      <p>
        Save keeps one draft in this browser. Download a copy to keep more. Scripted steps include the
        attached source. Review imported scripts before running.
      </p>
    </Modal>
  )
}
