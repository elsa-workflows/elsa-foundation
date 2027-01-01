// The compiler runs off the UI thread, including analysis of untrusted shared files.
export function runtime(status, notify) {
  let worker,
    timer,
    sequence = 0,
    running = false,
    waiting = false
  const queue = new Map()
  function watchdog(ms) {
    clearTimeout(timer)
    timer = setTimeout(
      () => stop("Execution timed out. Check for an unbounded loop and restart the engine."),
      ms,
    )
  }
  function stop(reason) {
    clearTimeout(timer)
    worker?.terminate()
    worker = undefined
    running = waiting = false
    for (const resolve of queue.values()) resolve({ error: reason })
    queue.clear()
    status(reason)
  }
  function start() {
    status("Loading")
    watchdog(60000)
    worker = new Worker("/engine.js", { type: "module" })
    worker.onerror = () => stop("The engine could not start. Check your connection and WebAssembly support.")
    worker.onmessage = ({ data }) => {
      if (data.ready) {
        clearTimeout(timer)
        status("Ready")
      } else if (data.event) {
        waiting = data.event.kind === "approval"
        if (waiting) clearTimeout(timer)
        notify(data.event)
      } else {
        const resolve = queue.get(data.id)
        queue.delete(data.id)
        if (!queue.size) clearTimeout(timer)
        resolve?.(data.result)
      }
    }
  }
  function ask(kind, source = "", argument = "") {
    if (!worker || running) return Promise.resolve({ error: "Engine busy" })
    const execute = kind === "run" || kind === "runVisual" || kind === "runBpmn"
    if (!queue.size || execute) watchdog(execute ? 15000 : 6000)
    if (execute) running = true
    const id = ++sequence
    return new Promise((resolve) => {
      queue.set(id, (result) => {
        if (execute) running = false
        resolve(result)
      })
      worker.postMessage({ id, kind, source, argument })
    })
  }
  return {
    start,
    ask,
    stop: () => stop("Stopped"),
    answer(answer) {
      if (!waiting) return
      waiting = false
      watchdog(15000)
      worker.postMessage({ answer })
    },
  }
}

export function linkFor(source, inputs) {
  const bytes = new TextEncoder().encode(JSON.stringify({ source, inputs }))
  if (bytes.length > 45000) throw Error("Too large to share. Download the file instead.")
  return (
    location.origin +
    "/#v1." +
    btoa(String.fromCharCode(...bytes))
      .replaceAll("+", "-")
      .replaceAll("/", "_")
  )
}

export function sharedFile() {
  if (!location.hash) return null
  try {
    if (!location.hash.startsWith("#v1.") || location.hash.length > 61000) throw Error()
    const bytes = Uint8Array.from(
      atob(location.hash.slice(4).replaceAll("-", "+").replaceAll("_", "/")),
      (c) => c.charCodeAt(0),
    )
    const { source, inputs } = JSON.parse(new TextDecoder().decode(bytes))
    if (
      typeof source !== "string" ||
      source.length > 12000 ||
      !inputs ||
      Array.isArray(inputs) ||
      typeof inputs !== "object" ||
      JSON.stringify(inputs).length > 4096 ||
      !Object.values(inputs).every((x) => typeof x === "string")
    )
      throw Error()
    return {
      title: "Shared workflow",
      source: source.replace(/\r\n?/g, "\n"),
      inputs,
      tip: "Review this shared script before running it. External actions are simulated.",
    }
  } catch {
    return { error: "Invalid or incomplete share link. Open an example or ask for a new link." }
  }
}
