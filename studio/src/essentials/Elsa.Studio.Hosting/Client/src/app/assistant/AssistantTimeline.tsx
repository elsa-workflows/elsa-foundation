import React from "react";
import { Check, CircleDot, Loader2, Wrench, X } from "lucide-react";
import type { AssistantPlanStep } from "./assistantTypes";
import type { AssistantTimelineEntry } from "./useAssistantSession";

export function AssistantTimeline({ entries, plan }: { entries: AssistantTimelineEntry[]; plan: AssistantPlanStep[] }) {
  if (entries.length === 0 && plan.length === 0) {
    return null;
  }

  return (
    <section className="assistant-timeline" aria-label="Assistant activity">
      {plan.length > 0 ? (
        <ol className="assistant-plan">
          {plan.map(step => (
            <li key={step.id} data-status={step.status}>
              <CircleDot size={12} /> {step.title}
            </li>
          ))}
        </ol>
      ) : null}
      {entries.map(entry => (
        <div key={entry.id} className="assistant-timeline-entry" data-kind={entry.kind} data-status={entry.kind === "tool" || entry.kind === "step" ? entry.status : undefined}>
          {renderEntry(entry)}
        </div>
      ))}
    </section>
  );
}

function renderEntry(entry: AssistantTimelineEntry) {
  if (entry.kind === "progress") {
    return <span className="assistant-timeline-progress"><Loader2 size={12} className="assistant-spin" /> {entry.label}</span>;
  }

  if (entry.kind === "step") {
    return (
      <span className="assistant-timeline-step">
        {entry.status === "completed" ? <Check size={12} /> : <Loader2 size={12} className="assistant-spin" />}
        Step {entry.stepIndex + 1}
      </span>
    );
  }

  return (
    <span className="assistant-timeline-tool">
      {toolIcon(entry.status, entry.succeeded)}
      <code>{entry.toolName}</code>
      {entry.summary ? <span className="assistant-timeline-tool-summary">{entry.summary}</span> : null}
    </span>
  );
}

function toolIcon(status: "requested" | "running" | "completed", succeeded?: boolean) {
  if (status === "completed") return succeeded === false ? <X size={12} /> : <Check size={12} />;
  if (status === "running") return <Loader2 size={12} className="assistant-spin" />;
  return <Wrench size={12} />;
}
