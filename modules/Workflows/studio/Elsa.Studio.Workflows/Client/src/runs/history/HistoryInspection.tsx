import { useStudioTimeZone, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { useCallback, useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from "react";
import { ArrowLeft, ChevronRight, Compass, ListTree } from "lucide-react";
import { CopyableIdentifier, StudioButton } from "@elsa-workflows/studio-ui";
import { getWorkflowHistoryEvent } from "./runtimeHistoryApi";
import type { RunHistorySelection, RuntimeHistoryEventDetails } from "./runtimeHistoryTypes";
import { CopyValueButton } from "../../executables/executableShared";
import { clearExecutionFocus, requestExecutionFocus, useExecutionFocusRequest } from "../activities/executionFocus";
import { HistoryCoverage, HistoryEventIcon, HistoryEventList, historyCompactInstant, historyEventLabel, historyEventTone, historyInstant } from "./historyPresentation";
import { useHistoryResource } from "./useHistoryResource";
import { useRunHistory } from "./useRunHistory";
import { runtimeValueContextId } from "../activities/RuntimeValueEvidence";

export interface PreparedHistoryEvent {
  contextIdentity: number | string; workflowExecutionId: string; historyEventId: string; value: RuntimeHistoryEventDetails;
}
export function HistoryInspection({ context, workflowExecutionId, selection, onBack, onActivity, onFocusTimeline, refreshKey = 0, focusOnSelection = true, preparedEvent, onEventUnavailable, variant = "panel", currentActivityExecutionId }: {
  context: StudioEndpointContext; workflowExecutionId: string; selection: Exclude<RunHistorySelection, null>;
  onBack?(): void; onActivity?(activityExecutionId: string): void;
  focusOnSelection?: boolean;
  preparedEvent?: PreparedHistoryEvent;
  onEventUnavailable?(target: Pick<PreparedHistoryEvent, "contextIdentity" | "workflowExecutionId" | "historyEventId">): void;
  refreshKey?: string | number; onFocusTimeline?(activityExecutionId: string): void;
  variant?: "panel" | "inline";
  currentActivityExecutionId?: string;
}) {
  useStudioTimeZone();
  const container = useRef<HTMLDivElement>(null);
  const focusedSelection = useRef<string | null>(null);
  const focusRequest = useExecutionFocusRequest();
  const shouldFocus = focusOnSelection && variant !== "inline";
  const focusKey = JSON.stringify([runtimeValueContextId(context), workflowExecutionId, selection.id]);
  useLayoutEffect(() => {
    requestExecutionFocus(focusRequest, shouldFocus && focusedSelection.current !== focusKey ? focusKey : null, {
      scope: focusKey, identity: focusKey,
      origin: document.activeElement instanceof HTMLElement ? document.activeElement : null
    });
    const intent = focusRequest.intent;
    return () => clearExecutionFocus(focusRequest, intent);
  }, [focusKey, shouldFocus, focusRequest]);
  const focusReady = useCallback(() => {
    const intent = focusRequest.intent;
    if (!shouldFocus || focusedSelection.current === focusKey || intent?.targetId !== focusKey) return;
    const heading = container.current?.querySelector<HTMLElement>("[data-history-heading]");
    if (!heading) return;
    focusedSelection.current = focusKey;
    clearExecutionFocus(focusRequest, intent);
    // Navigate only once the exact recorded target has rendered. Bring its inspection
    // context to the start of the usable pane, including stacked narrow layouts.
    heading.focus({ preventScroll: true });
    heading.closest<HTMLElement>(".wf-history-inspection")?.scrollIntoView?.({ block: "start", inline: "nearest" });
  }, [focusKey, shouldFocus, focusRequest]);
  const prepared = preparedEvent?.contextIdentity === runtimeValueContextId(context) && preparedEvent.workflowExecutionId === workflowExecutionId
    && preparedEvent.historyEventId === selection.id && preparedEvent.value.event.workflowExecutionId === workflowExecutionId
    && preparedEvent.value.event.historyEventId === selection.id ? preparedEvent : undefined;
  return <div ref={container}><HistoryEventInspection key={`${runtimeValueContextId(context)}:${workflowExecutionId}:${selection.id}`} context={context} workflowExecutionId={workflowExecutionId}
    historyEventId={selection.id} preparedEvent={prepared} onEventUnavailable={onEventUnavailable} refreshKey={refreshKey} onBack={onBack} onActivity={onActivity} onFocusTimeline={onFocusTimeline} onReady={focusReady} variant={variant} currentActivityExecutionId={currentActivityExecutionId} /></div>;
}

function HistoryFact({ label, value, copyValue, title, mono = false }: {
  label: string; value?: string | number | null; copyValue?: string; title?: string; mono?: boolean;
}) {
  const [message, setMessage] = useState("");
  const empty = value === undefined || value === null || value === "";
  const rawCopy = copyValue ?? (typeof value === "string" ? value : undefined);
  return <div className="wf-history-fact-row"><dt>{label}</dt><dd>{empty ? <span className="wf-history-fact-empty">Not recorded</span> : <>
    <span className="wf-history-fact-value" title={title ?? copyValue}>{mono ? <code>{value}</code> : value}</span>
    <span className="wf-history-fact-tools">
      {message ? <span className="wf-history-copy-state" role="status">{message}</span> : null}
      {rawCopy ? <CopyValueButton value={rawCopy} ariaLabel={`Copy ${label.toLowerCase()}`} copiedLabel={label} onCopied={() => setMessage("Copied")}
        onCopyFailed={() => setMessage("Copy failed")} /> : null}
    </span>
  </>}</dd></div>;
}

function HistoryEventInspection({ context, workflowExecutionId, historyEventId, onBack, onActivity, onFocusTimeline, preparedEvent, onEventUnavailable, refreshKey, onReady, variant, currentActivityExecutionId }: {
  context: StudioEndpointContext; workflowExecutionId: string; historyEventId: string;
  onBack?(): void; onActivity?(id: string): void; onFocusTimeline?(id: string): void;
  preparedEvent?: PreparedHistoryEvent;
  refreshKey: string | number; onReady(): void;
  onEventUnavailable?(target: Pick<PreparedHistoryEvent, "contextIdentity" | "workflowExecutionId" | "historyEventId">): void;
  variant: "panel" | "inline";
  currentActivityExecutionId?: string;
}) {
  const identity = JSON.stringify([workflowExecutionId, "event", historyEventId]);
  const resource = useHistoryResource(context, identity, signal => getWorkflowHistoryEvent(context, workflowExecutionId, historyEventId, signal), refreshKey,
    preparedEvent ? { contextIdentity: preparedEvent.contextIdentity, identity, value: preparedEvent.value } : undefined);
  const unavailable = useRef(onEventUnavailable); unavailable.current = onEventUnavailable;
  useEffect(() => {
    if (resource.status === "unavailable") unavailable.current?.({ contextIdentity: runtimeValueContextId(context), workflowExecutionId, historyEventId });
  }, [context, historyEventId, resource.status, workflowExecutionId]);
  const event = resource.value?.event;
  useEffect(() => { if (event) onReady(); }, [event, onReady]);
  const inline = variant === "inline";
  const owner = event?.activityExecutionId;
  const sameActivity = inline && owner === currentActivityExecutionId;
  const outcomes = event?.metadata["history.outcomeNames"];

  return <section className={`wf-history-inspection${inline ? " wf-history-inspection-inline" : ""}`} aria-label="History event details">
    {!inline && onBack ? (
      <div className="wf-history-nav-bar">
        <StudioButton type="button" variant="ghost" size="sm" className="wf-history-back" onClick={onBack}><ArrowLeft size={14} aria-hidden="true" /> Back to activity inspection</StudioButton>
      </div>
    ) : null}
    <div className="wf-history-inspection-body">
      {!inline ? (
        <header className="wf-history-header-card">
          <div className="wf-history-header-band">
            <span className="wf-history-header-icon" data-tone={event ? historyEventTone(event.name) : "neutral"}>
              {event ? <HistoryEventIcon name={event.name} size={17} /> : null}
            </span>
            <div className="wf-history-header-title">
              <span className="wf-history-eyebrow">Recorded event</span>
              <h3 data-history-heading tabIndex={-1}>{event ? historyEventLabel(event.name) : "History event"}</h3>
            </div>
            {event ? (
              <div className="wf-history-header-badges">
                <span className="wf-history-seq-pill" title={`Recorded position #${event.sequence}`}>#{event.sequence}</span>
              </div>
            ) : null}
          </div>
        </header>
      ) : event ? (
        <div className="wf-history-inline-meta">
          <span className="wf-history-seq-pill" title={`Recorded position #${event.sequence}`}>#{event.sequence}</span>
        </div>
      ) : null}

      {resource.error ? <p className="wf-history-message" role="status"><span>{resource.error}</span> <StudioButton type="button" size="sm" onClick={resource.retry}>Retry event</StudioButton></p> : null}

      {event && resource.value ? <>
        <div className="wf-history-card">
          <dl className="wf-history-facts">
            <HistoryFact label="Recorded position" value={event.sequence} mono />
            <HistoryFact label="Occurred" value={historyCompactInstant(event.occurredAt)} copyValue={event.occurredAt} title={historyInstant(event.occurredAt)} />
            {event.executableNodeId ? <HistoryFact label="Activity node" value={event.executableNodeId} mono /> : null}
            {outcomes ? <HistoryFact label="Recorded outcomes" value={outcomes} mono /> : null}
          </dl>
        </div>

        {owner && !sameActivity && (onActivity || onFocusTimeline) ? (
          <div className="wf-history-lifecycle-links">
            {onActivity ? <StudioButton type="button" size="sm" className="wf-history-action-btn" onClick={() => onActivity(owner)}><Compass size={14} aria-hidden="true" /><span>Inspect owning execution →</span></StudioButton> : null}
            {onFocusTimeline ? <StudioButton type="button" size="sm" className="wf-history-action-btn" onClick={() => onFocusTimeline(owner)}><ListTree size={14} aria-hidden="true" /><span>Focus this execution in timeline</span></StudioButton> : null}
          </div>
        ) : null}

        <details className="wf-history-disclosure wf-history-technical">
          <summary><ChevronRight size={14} className="wf-history-disclosure-chevron" aria-hidden="true" /><span>Technical details</span></summary>
          <div className="wf-history-disclosure-body">
            <dl className="wf-history-facts">
              <HistoryFact label="Event ID" value={event.historyEventId} mono />
              <HistoryFact label="Recorded" value={historyInstant(event.recordedAt)} />
              <HistoryFact label="Kind" value={event.name} mono />
              {owner ? <HistoryFact label="Activity execution" value={owner} mono /> : null}
              {event.parentActivityExecutionId ? <HistoryFact label="Parent execution" value={event.parentActivityExecutionId} mono /> : null}
              <HistoryFact label="Atomic commit group" value={event.commitId} mono />
              <HistoryFact label="Position in commit group" value={event.commitOrdinal} mono />
            </dl>
            <p className="wf-history-card-note">Events in one atomic group became durable together. Their position does not imply separately committed intermediate states.</p>
          </div>
        </details>

        <HistoryCoverage variant="disclosure" coverage={resource.value.coverage} readAt={resource.value.readAt} />
      </> : resource.status === "loading" ? <p className="wf-history-note" role="status">Loading exact recorded event…</p> : null}
    </div>
  </section>;
}

export function ActivityHistoryJournal({ context, workflowExecutionId, activityExecutionId, onOpenTimeline, onActivity, refreshKey = 0 }: {
  context: StudioEndpointContext; workflowExecutionId: string; activityExecutionId: string;
  onOpenTimeline?(activityExecutionId: string): void;
  onActivity?(activityExecutionId: string): void;
  refreshKey?: string | number;
}) {
  useStudioTimeZone();
  const [includeDescendants, setIncludeDescendants] = useState(false);
  const [expandedEventId, setExpandedEventId] = useState<string | null>(null);
  const sectionRef = useRef<HTMLElement>(null);
  const history = useRunHistory(context, workflowExecutionId, { activityExecutionId, includeDescendants });
  const value = history.value;
  const handleKeyDown = (event: ReactKeyboardEvent<HTMLElement>) => {
    if (!expandedEventId || event.key !== "Escape") return;
    const expandedId = expandedEventId;
    const expandedItem = [...(sectionRef.current?.querySelectorAll<HTMLLIElement>(".wf-history-event-item.is-expanded") ?? [])][0];
    if (!expandedItem || !(event.target instanceof Node) || !expandedItem.contains(event.target)) return;
    event.preventDefault();
    event.stopPropagation();
    setExpandedEventId(null);
    requestAnimationFrame(() => {
      const trigger = [...(sectionRef.current?.querySelectorAll<HTMLButtonElement>(".wf-history-event") ?? [])]
        .find(button => button.dataset.historyEventId === expandedId);
      trigger?.focus();
    });
  };
  return <section ref={sectionRef} className="wf-activity-history" aria-label="Activity journal" onKeyDown={handleKeyDown}>
    <p className="wf-history-note">This execution{includeDescendants ? " and its descendants" : " only"}.</p>
    <details className="wf-history-disclosure wf-history-technical"><summary><ChevronRight size={14} className="wf-history-disclosure-chevron" aria-hidden="true" /><span>Execution identity</span></summary><div className="wf-history-disclosure-body"><CopyableIdentifier label="Activity execution" value={activityExecutionId} scope={context} /></div></details>
    <label className="wf-history-checkbox"><input type="checkbox" checked={includeDescendants} onChange={event => setIncludeDescendants(event.target.checked)} />Include descendants</label>
    {history.error ? <p role="status">{history.error} <StudioButton type="button" size="sm" onClick={history.refresh}>Retry journal</StudioButton></p> : null}
    {value ? <><HistoryCoverage variant="disclosure" coverage={value.page.coverage} readAt={value.page.readAt} scopeComplete={value.page.scopeComplete} scopeLimitation={value.page.scopeLimitation} />
      <HistoryEventList
        compact
        hideActivityExecutionId={includeDescendants ? undefined : activityExecutionId}
        unloadedAfterSequence={value.next ? value.snapshotUpperSequence : undefined}
        items={value.items}
        expandedEventId={expandedEventId}
        onSelect={event => setExpandedEventId(current => current === event.historyEventId ? null : event.historyEventId)}
        renderExpanded={event => (
          <HistoryInspection
            context={context}
            workflowExecutionId={workflowExecutionId}
            selection={{ id: event.historyEventId }}
            variant="inline"
            focusOnSelection={false}
            currentActivityExecutionId={activityExecutionId}
            refreshKey={refreshKey}
            onActivity={onActivity}
            onFocusTimeline={onOpenTimeline}
          />
        )}
      />
      {!value.items.length ? <p>No recorded events in this activity range.</p> : null}
      {value.pending.length ? <StudioButton type="button" size="sm" onClick={history.showNew}>Show {value.pending.length} new journal events</StudioButton> : null}
      {value.next ? <StudioButton type="button" size="sm" disabled={history.loading} onClick={history.loadMore}>Load more journal events</StudioButton> : null}
    </> : history.loading ? <p role="status">Loading activity journal…</p> : null}
    {onOpenTimeline ? <p><StudioButton type="button" size="sm" onClick={() => onOpenTimeline(activityExecutionId)}>Focus this execution in timeline</StudioButton></p> : null}
  </section>;
}
