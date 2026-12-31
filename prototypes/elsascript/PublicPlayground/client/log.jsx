import React, { useEffect, useRef } from "react"
import { CheckCircle2, Clock3, CircleAlert, UserRound, Terminal } from "lucide-react"
const duration = (ms) => {
  for (const [size, label] of [
    [86400000, "d"],
    [3600000, "h"],
    [60000, "m"],
    [1000, "s"],
  ])
    if (ms && ms % size === 0) return ms / size + label
  return ms + "ms"
}
const show = (x) => (typeof x === "string" ? x || '""' : JSON.stringify(x))

export function Output({ event, result, busy, answer, error, jump }) {
  const log = useRef(null)
  useEffect(() => {
    log.current.scrollTop = 0
  }, [event, result, error])
  const task = event?.kind === "approval" && event.call.args[0]
  return (
    <section className="output panel" aria-label="Output">
      <div className="bar">
        <Terminal size={18} /> Output
        <div className="fill" />
        {result?.passed && (
          <span className="success">
            <CheckCircle2 size={15} /> Completed · {duration(result.elapsedMs)} virtual time
          </span>
        )}
      </div>
      <div className="log" ref={log}>
        <div role="status">
          {error ? (
            <div className="problem">
              <CircleAlert />
              {error}
            </div>
          ) : task ? (
            <div className="task">
              <span className="symbol purple">
                <UserRound size={18} />
              </span>
              <div className="fill">
                <b>{task.title}</b>
                <div>Assigned to {task.assignee}</div>
              </div>
              <button className="outline" onClick={() => answer("Reject")}>
                Reject
              </button>
              <button className="primary" onClick={() => answer("Approve")}>
                Approve
              </button>
            </div>
          ) : busy ? (
            <span className="row">
              <Clock3 size={16} />{" "}
              {event?.kind === "timer"
                ? "Advancing time by " + duration(event.to - event.from)
                : "Running workflow…"}
            </span>
          ) : result?.passed ? (
            <strong className="result">{show(result.result) ?? "Done"}</strong>
          ) : (
            "Run the workflow to see its result and activity log here."
          )}
        </div>
        {result?.steps?.map(({ call, replyAtMs, value, fault }, i) => (
          <button className="trace" key={i} onClick={() => jump(call)}>
            <span>{duration(call.atMs)}</span>
            <code>
              {call.name}({call.args.map(show).join(", ")})
            </code>
            <span>
              {fault || show(value)}
              {replyAtMs > call.atMs && " · " + duration(replyAtMs - call.atMs)}
            </span>
          </button>
        ))}
      </div>
    </section>
  )
}
