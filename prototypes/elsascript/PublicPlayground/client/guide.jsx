import React from "react"
import { Compass, X, Check } from "lucide-react"

const steps = [
  [
    "Run your first workflow",
    "Orders over 500 need approval. Leave the amount at 750 and select Run workflow.",
  ],
  [
    "You’re the manager",
    "Elsa has paused at requestApproval. Choose Approve or Reject below to finish the run.",
  ],
  ["Take the other path", "Change the amount under Inputs to 250 and run again. Can you predict the result?"],
  [
    "Change the rule",
    "Keep 250 as the amount. In the editor, replace 500 with 100, run again and make the decision.",
  ],
  [
    "You changed a business rule",
    "Your 250 order now needs approval. Try Delivery reminder next to watch two days pass in a second.",
  ],
]

export function Guide({ stage, tip, next, close, help }) {
  const [title, body] = stage === null ? ["Try it", tip] : steps[stage]
  return (
    <aside className="guide" aria-label="Walkthrough" aria-live="polite">
      <span className="guideIcon">{stage === 4 ? <Check /> : <Compass />}</span>
      <div className="fill">
        <div className="guideTitle">
          {title}
          {stage !== null && <small>{stage === 4 ? "Complete" : "Step " + (stage + 1) + " of 4"}</small>}
        </div>
        {help || body}
      </div>
      {stage === 4 && (
        <button className="outline" onClick={next}>
          Try a timer
        </button>
      )}
      <button aria-label="Close guide" onClick={close}>
        <X />
      </button>
    </aside>
  )
}

export function progress(stage, result, input, source) {
  if (stage === null || !result.passed) return stage
  const approval = result.steps.some((s) => s.call.name === "requestApproval")
  if (stage <= 1 && approval) return 2
  if (stage === 2 && !approval && input.amount === 250) return 3
  if (stage === 3 && approval && input.amount === 250 && /amount\s*>\s*100\b/.test(source)) return 4
  return stage
}
