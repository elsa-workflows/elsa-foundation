import React, { useEffect, useMemo, useRef, useState } from "react"
import { createRoot } from "react-dom/client"
import {
  Workflow,
  Share2,
  Download,
  Play,
  RotateCcw,
  Library,
  Compass,
  Braces,
  Square,
  ChevronDown,
  BookOpen,
  Check,
  SlidersHorizontal,
  WandSparkles,
} from "lucide-react"
import { ScriptLink, ScriptEditor } from "../../Studio/Client/src/scriptEditor"
import { examples } from "./examples"
import { runtime, sharedFile, linkFor } from "./runtime"
import { Diagram } from "./diagram"
import { Output } from "./log"
import { Guide, progress } from "./guide"
import { Modal, LibraryList } from "./dialogs"
import "./style.css"

const Designer = React.lazy(() => import("./visual/Designer"))
const shared = sharedFile()
const first = shared?.source != null ? shared : examples[0]
const empty = []
const initial = (inputs, name, type) =>
  Object.hasOwn(inputs, name) ? inputs[name] : ({ Int: "0", Bool: "false", String: "" }[type] ?? "")

function argumentsFor(fields, values) {
  return Object.fromEntries(
    Object.entries(fields).map(([name, type]) => {
      const raw = initial(values, name, type)
      if (type === "String") return [name, raw]
      try {
        const value = JSON.parse(raw)
        if (type === "Int" && !Number.isSafeInteger(value)) throw Error()
        return [name, value]
      } catch {
        throw Error("Enter a valid " + type + " for " + name + ".")
      }
    }),
  )
}

function App() {
  const [file, setFile] = useState(first),
    [source, setSource] = useState(first.source),
    [values, setValues] = useState(first.inputs)
  const [status, setStatus] = useState("Loading"),
    [check, setCheck] = useState(null),
    [library, setLibrary] = useState([])
  const [busy, setBusy] = useState(false),
    [event, setEvent] = useState(),
    [result, setResult] = useState()
  const [dialog, setDialog] = useState(""),
    [link, setLink] = useState(""),
    [copied, setCopied] = useState(false)
  const [guided, setGuided] = useState(true),
    [stage, setStage] = useState(first === examples[0] ? 0 : null)
  const [message, setMessage] = useState(shared?.error),
    [version, setVersion] = useState(0)
  const [visual, setVisual] = useState(false)
  const [draft, setDraft] = useState()
  const [flowDraft, setFlowDraft] = useState()
  const [bpmnDraft, setBpmnDraft] = useState()
  const [design, setDesign] = useState("Sequence")
  const flow = design === "Flowchart",
    bpmn = design === "BPMN"
  const [pane, setPane] = useState("script")
  const nav = useRef(null)
  const engine = useMemo(() => runtime(setStatus, setEvent), [])
  const ready = status === "Ready",
    current = check?.source === source && ready
  const valid = current && !check.error
  const fields = check?.inputs ?? {}
  const active = useMemo(() => (event?.call ? [event.call] : empty), [event])
  const issue = useMemo(
    () => (current && check.error ? { message: check.error, range: check.range } : undefined),
    [current, check],
  )
  const name = (check?.entry || "Workflow") + ".elsa"

  useEffect(() => {
    engine.start()
    return engine.stop
  }, [])
  useEffect(() => {
    if (ready)
      engine.ask("library").then((x) => {
        if (Array.isArray(x)) setLibrary(x)
      })
  }, [ready])
  useEffect(() => {
    if (!ready || busy || current) return
    let cancelled = false
    const handle = setTimeout(async () => {
      const reply = await engine.ask("check", source)
      if (!cancelled) setCheck({ ...reply, source })
    }, 125)
    return () => {
      clearTimeout(handle)
      cancelled = true
    }
  }, [source, ready, busy, current])
  useEffect(() => {
    if (visual) return
    function shortcut(e) {
      if ((e.metaKey || e.ctrlKey) && e.key === "Enter" && !dialog) {
        e.preventDefault()
        if (!busy && valid) run()
      }
    }
    window.addEventListener("keydown", shortcut)
    return () => window.removeEventListener("keydown", shortcut)
  })

  function clear() {
    setMessage("")
    setResult(undefined)
    setEvent(undefined)
  }
  function switchMode(next) {
    if (next === visual) return
    clear()
    setVisual(next)
  }
  function stop() {
    engine.stop()
    engine.start()
    clear()
  }
  function answer(value) {
    setEvent(undefined)
    engine.answer(value)
  }
  function open(example, stayInDesigner = false) {
    if (source !== file.source && !confirm("Replace your edited script? Download it first to keep a copy."))
      return
    clear()
    setVisual(stayInDesigner)
    setPane("script")
    setFile(example)
    setSource(example.source)
    setValues(example.inputs)
    setCheck(null)
    setVersion((v) => v + 1)
    setDialog("")
    setGuided(true)
    setStage(example === examples[0] ? 0 : null)
    if (location.hash) history.replaceState(null, "", location.pathname)
    return true
  }
  function jump(item) {
    const offset = source
      .split("\n")
      .slice(0, item.line - 1)
      .reduce((sum, line) => sum + line.length + 1, 0)
    setPane("script")
    requestAnimationFrame(() => nav.current?.jump(offset + (item.column || 1) - 1))
  }
  async function run() {
    let inputs
    try {
      inputs = argumentsFor(fields, values)
    } catch (e) {
      setMessage(e.message)
      return
    }
    await execute("run", source, inputs)
  }
  async function execute(kind, program, inputs, finish) {
    clear()
    setBusy(true)
    const reply = await engine.ask(kind, program, JSON.stringify(inputs))
    setBusy(false)
    setEvent(undefined)
    if (reply.error === "Stopped") return
    setResult(finish ? finish(reply) : reply)
    if (kind === "run") setStage(progress(stage, reply, inputs, source))
  }
  async function format() {
    if (!valid || busy) return
    const reply = await engine.ask("format", source)
    if (reply.error) setMessage(reply.error)
    else {
      clear()
      setSource((s) => (s === source ? reply.source : s))
    }
  }
  function download() {
    const a = document.createElement("a")
    a.href = URL.createObjectURL(new Blob([source], { type: "text/plain;charset=utf-8" }))
    a.download = name
    a.click()
    setTimeout(() => URL.revokeObjectURL(a.href), 1000)
  }
  function share() {
    try {
      const inputs = Object.fromEntries(
        Object.entries(fields).map(([key, type]) => [key, initial(values, key, type)]),
      )
      setLink(linkFor(source, inputs))
      setCopied(false)
      setDialog("Share workflow")
    } catch (e) {
      setMessage(e.message)
    }
  }
  async function copy() {
    try {
      await navigator.clipboard.writeText(link)
      setCopied(true)
    } catch {
      document.querySelector("#share").select()
    }
  }
  const lookup = async (doc, pos) => {
    if (!ready || busy) return
    const data = await engine.ask("query", doc, String(pos))
    return data.items ? data : undefined
  }
  const error = message || issue?.message || result?.error
  return (
    <>
      <header className="app-header">
        <img src="/icon.png" alt="" width="34" height="34" />
        <h1>Elsa Playground</h1>
        <div className="author-mode" role="group" aria-label="Authoring mode">
          <button aria-pressed={!visual} disabled={busy} onClick={() => switchMode(false)}>
            <Braces />
            ElsaScript
          </button>
          <button aria-pressed={visual} disabled={busy || !library.length} onClick={() => switchMode(true)}>
            <Workflow />
            Designer
          </button>
        </div>
        <span className="preview">Preview</span>
        <div className="fill" />
        <button disabled={busy} onClick={() => open(examples[0])} aria-label="Start tour">
          <Compass />
          <span>Guided tour</span>
        </button>
        <button onClick={() => setDialog("Activity library")} aria-label="Activity library">
          <Library />
          <span>Activity library</span>
        </button>
        <a href="https://v4.elsaworkflows.io/" rel="noreferrer" target="_blank" aria-label="Documentation">
          <BookOpen />
          <span>Docs</span>
        </a>
      </header>
      {visual && (
        <React.Suspense fallback={<main>Opening the designer…</main>}>
          <Designer
            library={library}
            exports={valid ? check.exports : empty}
            source={source}
            key={design}
            flow={flow}
            bpmn={bpmn}
            switchDesign={(next) => {
              clear()
              setDesign(next)
            }}
            draft={bpmn ? bpmnDraft : flow ? flowDraft : draft}
            setDraft={bpmn ? setBpmnDraft : flow ? setFlowDraft : setDraft}
            execute={execute}
            busy={busy}
            event={event}
            result={result}
            answer={answer}
            status={status}
            stop={stop}
            clear={clear}
            editScript={(line) => {
              switchMode(false)
              jump({ line })
            }}
            showExample={() => open(examples.find((e) => e.title === "Check the warehouse"))}
            restoreScript={(text) =>
              open(
                {
                  source: text,
                  inputs: {},
                  title: "Attached script",
                  tip: "This script supplies activities for your visual workflow.",
                },
                true,
              )
            }
          />
        </React.Suspense>
      )}
      <main hidden={visual}>
        <div className="tools">
          <button
            className="example outline"
            disabled={busy}
            onClick={() => setDialog("Examples")}
            aria-label="Choose example"
          >
            {file.title}
            <ChevronDown />
          </button>
          <div className="fill" />
          <button onClick={download} title="Download .elsa" aria-label="Download .elsa">
            <Download />
            <span>Download</span>
          </button>
          <button onClick={share} disabled={!valid} aria-label="Share">
            <Share2 />
            <span>Share</span>
          </button>
          {busy ? (
            <button className="outline" onClick={stop}>
              <Square /> Stop
            </button>
          ) : !ready && status !== "Loading" ? (
            <button
              className="outline"
              onClick={() => {
                clear()
                setCheck(null)
                engine.start()
              }}
            >
              Restart engine
            </button>
          ) : (
            <button className="primary" title="Ctrl or Cmd + Enter" disabled={!valid} onClick={run}>
              <Play fill="currentColor" />
              {ready ? "Run workflow" : "Loading engine…"}
            </button>
          )}
        </div>
        {valid && check.exports?.length > 0 && (
          <button
            className="export-banner"
            disabled={busy}
            onClick={() => {
              if (bpmn) setDesign("Sequence")
              switchMode(true)
            }}
          >
            <Workflow />
            Use {check.exports.map((x) => x.name).join(", ")} in the designer
          </button>
        )}
        {guided && (
          <Guide
            stage={stage === 0 && event?.kind === "approval" ? 1 : stage}
            tip={file.tip}
            close={() => setGuided(false)}
            next={() => open(examples[2])}
            help={
              stage === 3 && event?.kind === "approval"
                ? "The lower threshold brought the manager back. Choose Approve or Reject below."
                : null
            }
          />
        )}
        <div className="pane-switch" role="group" aria-label="Workspace view">
          <button aria-pressed={pane === "script"} onClick={() => setPane("script")}>
            Script
          </button>
          <button aria-pressed={pane === "diagram"} onClick={() => setPane("diagram")}>
            Diagram
          </button>
        </div>
        <div className="workspace" data-pane={pane}>
          <section className="panel editor">
            <div className="bar">
              <Braces size={18} />
              {name}
              <div className="fill" />
              <button disabled={!ready || busy} onClick={() => nav.current.suggest()}>
                Suggest
              </button>
              <button disabled={!valid || busy} onClick={format} title="Shift+Alt+F">
                <WandSparkles />
                Format
              </button>
              <button
                disabled={busy}
                onClick={() => open(file)}
                aria-label="Reset example"
                title="Reset example"
              >
                <RotateCcw />
              </button>
            </div>
            <ScriptLink.Provider
              value={{
                colors: current ? check.colors : undefined,
                issue,
                running: active,
                nav,
                cursor: () => {},
                format,
                save: download,
                lookup,
              }}
            >
              <ScriptEditor
                key={version}
                document={{ value: source, uri: name, language: "elsascript" }}
                ariaLabel="Workflow source"
                readOnly={busy}
                onChange={(doc) => {
                  clear()
                  setSource(doc.value)
                }}
              />
            </ScriptLink.Provider>
            <div className="inputs">
              <div className="row">
                <SlidersHorizontal size={16} /> Inputs
              </div>
              {Object.entries(fields).map(([key, type]) => (
                <label key={key}>
                  {key}
                  <input
                    aria-label={key}
                    type={type === "Int" ? "number" : "text"}
                    disabled={busy}
                    value={initial(values, key, type)}
                    onChange={(e) => {
                      clear()
                      setValues({ ...values, [key]: e.target.value })
                    }}
                  />
                  <small>{type}</small>
                </label>
              ))}
              {valid && !Object.keys(fields).length && <span>No inputs</span>}
            </div>
          </section>
          <Diagram
            key={version}
            activities={check?.activities}
            tree={valid ? check.tree : null}
            jump={jump}
            focus={event?.call}
          />
        </div>
        <Output
          event={event}
          result={result}
          busy={busy}
          answer={answer}
          error={!ready && status !== "Loading" ? status : error}
          jump={jump}
        />
        <footer>
          <span className={"dot " + (ready ? "ready" : "")} />
          {ready ? "Runs in your browser" : status === "Loading" ? "Loading ElsaScript…" : "Engine offline"}
          <span>·</span>External services are simulated.
        </footer>
      </main>
      {dialog && (
        <Modal title={dialog} close={() => setDialog("")}>
          {dialog === "Examples" ? (
            examples.map((x) => (
              <button key={x.title} className="choice" onClick={() => open(x)}>
                <div className="fill">
                  <b>{x.title}</b>
                  <div>{x.lesson}</div>
                </div>
                {x === file && <Check />}
              </button>
            ))
          ) : dialog === "Activity library" ? (
            <LibraryList items={library} />
          ) : (
            <>
              <p>
                Anyone with this link can read your script and its inputs. Remove confidential data first.
                Opening a link never starts a run.
              </p>
              <input
                id="share"
                aria-label="Share link"
                value={link}
                readOnly
                onFocus={(e) => e.target.select()}
              />
              <button className="primary" onClick={copy}>
                {copied ? "Copied" : "Copy link"}
              </button>
            </>
          )}
        </Modal>
      )}
    </>
  )
}
createRoot(document.getElementById("root")).render(<App />)
