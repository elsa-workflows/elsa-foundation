import { formatStudioDate, formatStudioDateParts, resolveStudioTimeZone, useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import type { ReactNode } from "react";
import { Activity, ChevronRight, CircleAlert, CircleCheck, CirclePlay, CircleSlash } from "lucide-react";
import type { RuntimeHistoryCoverage, RuntimeHistoryEvent } from "./runtimeHistoryTypes";
import { humanizeTypeName } from "../../shared/workflowFormatting";

const labels: ReadonlyMap<string, string> = new Map([
  ["ActivityStarted", "Activity started"],
  ["ActivityCompleted", "Activity completed"],
  ["ActivityFaulted", "Activity faulted"],
  ["ActivityCancelled", "Activity cancelled"],
  ["RunCancelled", "Run cancelled"]
]);
export function historyEventLabel(name: string) { return labels.get(name) ?? humanizeTypeName(name); }

export function historyClock(value: string | null) {
  if (!value) return "Time unknown";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : formatStudioDateParts(date).time;
}
/** An event's time in the list. The heading above it carries the date and the offset, so the time stays short. */
function historyRowTime(value: string) {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return { heading: value, clock: value };
  const parts = formatStudioDateParts(date);
  return { heading: `${parts.date} · ${parts.offset}`, clock: parts.clock };
}
export function historyInstant(value?: string | null) {
  if (!value) return "Not recorded";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : `${formatStudioDate(date)} · ${value}`;
}
export function historyCompactInstant(value?: string | null) {
  if (!value) return "Not recorded";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : formatStudioDate(date);
}
export function historyZone() { return resolveStudioTimeZone(); }

function historyCoverageLabel(coverage: RuntimeHistoryCoverage, scopeComplete: boolean) {
  return [
    coverage.state === "unsupported" ? "This host does not support durable history."
      : coverage.state === "partial" ? "Partial recorded history." : null,
    scopeComplete ? null : "This execution scope is incomplete."
  ].filter(Boolean).join(" ");
}

/** Says what is missing from the recorded history, and renders nothing when nothing is. */
export function HistoryCoverage({ coverage, scopeComplete = true, scopeLimitation, readAt, variant = "banner" }: {
  coverage: RuntimeHistoryCoverage; scopeComplete?: boolean; scopeLimitation?: string | null; readAt: string;
  variant?: "banner" | "disclosure";
}) {
  useStudioTimeZone();
  if (coverage.state === "complete" && scopeComplete) return null;
  const label = historyCoverageLabel(coverage, scopeComplete);
  const limitations = [...new Set([coverage.limitation, scopeLimitation])].filter(Boolean);
  const facts = <dl className="wf-history-facts">
    <div className="wf-history-fact-row"><dt>Inspection observed</dt><dd>{historyInstant(readAt)}</dd></div>
    <div className="wf-history-fact-row"><dt>Available positions</dt><dd>{coverage.lastSequence > 0 ? `${coverage.firstSequence}–${coverage.lastSequence}`
      : coverage.state === "unsupported" ? "Not available" : "No retained events"}</dd></div>
    {coverage.purgedThroughSequence > 0 ? <div className="wf-history-fact-row"><dt>Purged through</dt><dd>{coverage.purgedThroughSequence}</dd></div> : null}
    <div className="wf-history-fact-row"><dt>Capture profile</dt><dd>{coverage.policyId ? `${coverage.policyId} v${coverage.policyVersion}` : "Not recorded"}</dd></div>
    <div className="wf-history-fact-row"><dt>Supported event kinds</dt><dd>{coverage.supportedKinds.length ? coverage.supportedKinds.map(historyEventLabel).join(", ") : "None"}</dd></div>
  </dl>;

  if (variant === "disclosure") {
    return <details className="wf-history-disclosure wf-history-coverage-disclosure">
      <summary>
        <ChevronRight size={14} className="wf-history-disclosure-chevron" aria-hidden="true" />
        <span>Recording coverage</span>
        <small>{!scopeComplete ? "Incomplete scope" : coverage.state === "unsupported" ? "Unsupported" : "Partial"}</small>
      </summary>
      <div className="wf-history-disclosure-body">
        <p className="wf-history-coverage-lead" role="status">{label}</p>
        {limitations.map(item => <p key={item} className="wf-history-coverage-lead">{item}</p>)}
        {facts}
      </div>
    </details>;
  }

  return <div className="wf-history-coverage" data-state={coverage.state} role="status">
    <p>{label}</p>
    {limitations.map(item => <p key={item}>{item}</p>)}
    <details className="wf-history-coverage-details"><summary><ChevronRight size={13} className="wf-history-disclosure-chevron" aria-hidden="true" /><span>Recording coverage</span></summary>{facts}</details>
  </div>;
}

export type HistoryEventTone = "danger" | "success" | "accent" | "neutral";

export function historyEventTone(name: string): HistoryEventTone {
  switch (name) {
    case "ActivityFaulted": return "danger";
    case "ActivityCompleted": return "success";
    case "ActivityStarted": return "accent";
    default: return "neutral";
  }
}

export function HistoryEventIcon({ name, size }: { name: string; size: number }) {
  const props = { size, "aria-hidden": true as const };
  switch (name) {
    case "ActivityFaulted": return <CircleAlert {...props} />;
    case "ActivityCompleted": return <CircleCheck {...props} />;
    case "ActivityStarted": return <CirclePlay {...props} />;
    case "ActivityCancelled":
    case "RunCancelled": return <CircleSlash {...props} />;
    default: return <Activity {...props} />;
  }
}

export function HistoryEventList({ items, selectedEventId, expandedEventId, onSelect, labelForEvent, compact = false, unloadedAfterSequence, hideActivityExecutionId, renderExpanded }: {
  items: RuntimeHistoryEvent[]; selectedEventId?: string | null; expandedEventId?: string | null; onSelect(event: RuntimeHistoryEvent): void;
  labelForEvent?(event: RuntimeHistoryEvent): string | null; compact?: boolean; unloadedAfterSequence?: number; hideActivityExecutionId?: string;
  renderExpanded?(event: RuntimeHistoryEvent): ReactNode;
}) {
  useStudioTimeZone();
  const expandable = Boolean(renderExpanded);
  return <ol className={`wf-history-events${compact ? " wf-history-events-compact" : ""}${expandable ? " is-expandable" : ""}`} aria-label={compact ? "Activity journal events" : "Run history events"}>
    {items.map((event, index) => {
      const { heading, clock } = historyRowTime(event.occurredAt);
      const previous = items[index - 1];
      const gap = unloadedAfterSequence !== undefined && event.sequence > unloadedAfterSequence && (!previous || previous.sequence <= unloadedAfterSequence);
      const actor = labelForEvent?.(event) || (event.activityExecutionId && event.activityExecutionId !== hideActivityExecutionId ? `Execution ${event.activityExecutionId}` : null);
      const expanded = expandable && expandedEventId === event.historyEventId;
      return <li key={event.historyEventId} className={expanded ? "wf-history-event-item is-expanded" : "wf-history-event-item"}>
        {gap ? <p className="wf-history-range-gap" role="note">Earlier snapshot history is not fully loaded. The following events arrived after position #{unloadedAfterSequence}.</p> : null}
        {!previous || historyRowTime(previous.occurredAt).heading !== heading ? <p className="wf-history-date">{heading}</p> : null}
        <button type="button" className="wf-history-event"
          aria-pressed={expandable ? undefined : selectedEventId === event.historyEventId}
          aria-expanded={expandable ? expanded : undefined}
          data-history-event-id={event.historyEventId} data-history-sequence={event.sequence}
          onClick={() => onSelect(event)}>
          <time dateTime={event.occurredAt} title={historyInstant(event.occurredAt)}>{clock}</time>
          <span className="wf-history-event-icon" data-tone={historyEventTone(event.name)}><HistoryEventIcon name={event.name} size={14} /></span>
          <span className="wf-history-event-body"><strong>{historyEventLabel(event.name)}</strong>
            {actor ? <small className="wf-history-event-meta">{actor}</small> : null}
          </span>
          {expandable
            ? <ChevronRight size={14} className="wf-history-event-chevron" aria-hidden="true" />
            : <span className="wf-history-position" aria-label={`Recorded position ${event.sequence}`}>#{event.sequence}</span>}
        </button>
        {expanded ? <div className="wf-history-event-inline-detail">{renderExpanded!(event)}</div> : null}
      </li>;
    })}
  </ol>;
}
