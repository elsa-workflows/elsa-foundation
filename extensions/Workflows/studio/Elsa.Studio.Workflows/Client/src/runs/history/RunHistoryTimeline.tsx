import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { useEffect, useId, useRef, useState } from "react";
import type { ReactNode } from "react";
import { ArrowDownToLine, Info, ListFilter, ListTree, Pause, Play, RefreshCw, X } from "lucide-react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { AnchoredPopover, StudioButton, StudioField, StudioSearchInput } from "@elsa-workflows/studio-ui";
import type { RuntimeHistoryEvent } from "./runtimeHistoryTypes";
import type { ActivityExecutionStateSummary } from "../../workflow-model/workflowTypes";
import { AcceptedWorkflowChanges } from "./AcceptedWorkflowChanges";
import { HistoryCoverage, HistoryEventList, historyClock, historyEventLabel, historyZone } from "./historyPresentation";
import { useRunHistory } from "./useRunHistory";
import { defaultHistoryFilters, type RunHistoryFilters } from "./historyLocation";
import "./runHistory.css";

export function RunHistoryTimeline({ context, workflowExecutionId, filters, onFiltersChange, selectedActivityExecutionId,
  selectedActivityLabel, selectedEventId, selectedEvent, onSelectEvent, labelForEvent, enabled = true, onManualNavigation, onCommittedAdvance, headerActions, overviewContent, embedded = false, activities = [], labelForActivity }: {
  context: StudioEndpointContext; workflowExecutionId: string; filters: RunHistoryFilters;
  onFiltersChange(filters: RunHistoryFilters): void; selectedActivityExecutionId?: string | null; selectedActivityLabel?: string;
  selectedEventId?: string | null; onSelectEvent(event: RuntimeHistoryEvent): void;
  selectedEvent?: RuntimeHistoryEvent;
  labelForEvent?(event: RuntimeHistoryEvent): string | null; enabled?: boolean;
  onManualNavigation?(): void;
  onCommittedAdvance?(): void;
  activities?: readonly ActivityExecutionStateSummary[];
  labelForActivity?(activity: ActivityExecutionStateSummary): string;
  headerActions?: ReactNode;
  overviewContent?: ReactNode;
  embedded?: boolean;
}) {
  useStudioTimeZone();
  const history = useRunHistory(context, workflowExecutionId, { activityExecutionId: filters.activityExecutionId,
    includeDescendants: filters.includeDescendants, search: filters.search }, enabled, onCommittedAdvance);
  const [search, setSearch] = useState(filters.search);
  const [followEnd, setFollowEnd] = useState(false);
  const [filtersOpen, setFiltersOpen] = useState(false);
  const [overviewOpen, setOverviewOpen] = useState(false);
  const filtersPopoverId = useId();
  const overviewPopoverId = useId();
  const filtersTriggerRef = useRef<HTMLButtonElement>(null);
  const overviewTriggerRef = useRef<HTMLButtonElement>(null);
  const end = useRef<HTMLDivElement>(null);
  const window = history.value;
  const items = window?.items ?? [];
  const outsideSelection = selectedEvent?.workflowExecutionId === workflowExecutionId && selectedEvent.historyEventId === selectedEventId
    && !items.some(event => event.historyEventId === selectedEventId) ? selectedEvent : null;
  const pending = window?.pending.length ?? 0;
  const showNew = history.showNew;
  const hasActiveFilters = Boolean(filters.search || filters.activityExecutionId);
  const scopeLabel = filters.activityExecutionId
    ? filters.activityExecutionId === selectedActivityExecutionId
      ? selectedActivityLabel || "Selected execution"
      : `Execution ${filters.activityExecutionId}`
    : null;

  useEffect(() => { setSearch(filters.search); }, [filters.search]);
  useEffect(() => { if (followEnd && pending) showNew(); }, [followEnd, showNew, pending]);
  useEffect(() => { if (followEnd && enabled) end.current?.scrollIntoView({ block: "nearest" }); }, [enabled, followEnd, items.length]);
  useEffect(() => {
    if (!filtersOpen && !overviewOpen) return;
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key !== "Escape") return;
      event.preventDefault();
      if (filtersOpen) { setFiltersOpen(false); filtersTriggerRef.current?.focus(); }
      else { setOverviewOpen(false); overviewTriggerRef.current?.focus(); }
    };
    document.addEventListener("keydown", handleKeyDown);
    return () => document.removeEventListener("keydown", handleKeyDown);
  }, [filtersOpen, overviewOpen]);

  const revealNew = () => {
    onManualNavigation?.();
    history.showNew();
    requestAnimationFrame(() => {
      const rows = end.current?.parentElement?.querySelectorAll<HTMLButtonElement>(".wf-history-event");
      // One deliberate reveal, independent of the persistent Follow latest preference.
      rows?.[rows.length - 1]?.focus();
      end.current?.scrollIntoView({ block: "nearest" });
    });
  };
  const change = (value: Partial<RunHistoryFilters>) => { onManualNavigation?.(); setFollowEnd(false); onFiltersChange({ ...filters, ...value }); };
  const clearFilters = () => { onManualNavigation?.(); setSearch(""); onFiltersChange(defaultHistoryFilters); };

  return <section className={`wf-run-history${embedded ? " is-embedded" : ""}`} aria-label="Run timeline" aria-busy={history.loading}>
    <header className="wf-history-heading">
      <div className="wf-history-title-group">
        {!embedded ? <>
          <ListTree size={15} aria-hidden="true" />
          <h3>Timeline</h3>
        </> : <span className="wf-history-embedded-label">Runtime events</span>}
        {window ? <span className="wf-history-title-count" title={`Recorded order · ${historyZone()} · ${items.length} loaded · ${window.scannedCount} snapshot records searched`}>{items.length}</span> : null}
      </div>
      <div className="wf-history-heading-actions" role="toolbar" aria-label="Timeline controls">
        <StudioButton
          ref={filtersTriggerRef}
          type="button"
          variant="ghost"
          size="sm"
          className="wf-history-toolbar-btn"
          aria-label="Filter events"
          title="Filter events"
          aria-haspopup="dialog"
          aria-expanded={filtersOpen}
          aria-controls={filtersOpen ? filtersPopoverId : undefined}
          data-active={hasActiveFilters || undefined}
          onClick={() => { setOverviewOpen(false); setFiltersOpen(open => !open); }}
        >
          <ListFilter size={14} aria-hidden="true" />
          {hasActiveFilters ? <span className="wf-history-toolbar-dot" aria-hidden="true" /> : null}
        </StudioButton>
        <StudioButton
          type="button"
          variant="ghost"
          size="sm"
          className="wf-history-toolbar-btn"
          aria-pressed={history.following}
          aria-label={history.following ? "Pause live updates" : "Resume live updates"}
          title={history.following ? "Live updates active · click to pause" : "Live updates paused · click to resume"}
          onClick={() => { onManualNavigation?.(); history.setFollowing(!history.following); }}
        >
          {history.following ? <Pause size={14} aria-hidden="true" /> : <Play size={14} aria-hidden="true" />}
        </StudioButton>
        <StudioButton
          type="button"
          variant="ghost"
          size="sm"
          className="wf-history-toolbar-btn"
          aria-pressed={followEnd}
          aria-label={followEnd ? "Following latest" : "Follow latest"}
          title={followEnd ? "Following latest events" : "Follow latest events"}
          onClick={() => { onManualNavigation?.(); setFollowEnd(!followEnd); }}
        >
          <ArrowDownToLine size={14} aria-hidden="true" />
        </StudioButton>
        <StudioButton
          type="button"
          variant="ghost"
          size="sm"
          className="wf-history-toolbar-btn"
          aria-label="Refresh run history"
          title="Refresh timeline"
          onClick={() => { onManualNavigation?.(); history.refresh(); }}
        >
          <RefreshCw size={14} aria-hidden="true" />
        </StudioButton>
        {overviewContent ? (
          <StudioButton
            ref={overviewTriggerRef}
            type="button"
            variant="ghost"
            size="sm"
            className="wf-history-toolbar-btn"
            aria-label="Run overview"
            title="Run overview"
            aria-haspopup="dialog"
            aria-expanded={overviewOpen}
            aria-controls={overviewOpen ? overviewPopoverId : undefined}
            onClick={() => { setFiltersOpen(false); setOverviewOpen(open => !open); }}
          >
            <Info size={14} aria-hidden="true" />
          </StudioButton>
        ) : null}
        {headerActions}
      </div>
    </header>

    <AnchoredPopover
      anchorRef={filtersTriggerRef}
      open={filtersOpen}
      id={filtersPopoverId}
      role="dialog"
      aria-label="Filter events"
      className="wf-history-popover"
      minWidth={300}
      maxHeight={460}
      onDismiss={() => setFiltersOpen(false)}
      onKeyDown={event => {
        if (event.key === "Escape") {
          event.preventDefault();
          event.stopPropagation();
          setFiltersOpen(false);
          filtersTriggerRef.current?.focus();
        }
      }}
    >
      <div className="wf-history-popover-content">
        <div className="wf-history-popover-header">
          <strong>Filter events</strong>
          {hasActiveFilters ? <StudioButton type="button" variant="ghost" size="sm" onClick={clearFilters}>Clear filters</StudioButton> : null}
        </div>
        <div className="wf-history-popover-fields">
          <StudioField label="Scope"><select aria-label="History scope" value={filters.activityExecutionId ?? ""} onChange={event => change({ activityExecutionId: event.target.value || null, includeDescendants: false })}>
            <option value="">Entire run</option>
            {selectedActivityExecutionId ? <option value={selectedActivityExecutionId}>{selectedActivityLabel ?? "Selected activity"} · selected execution</option> : null}
            {filters.activityExecutionId && filters.activityExecutionId !== selectedActivityExecutionId ? <option value={filters.activityExecutionId}>Execution {filters.activityExecutionId}</option> : null}
          </select></StudioField>
          {filters.activityExecutionId ? <label className="wf-history-checkbox"><input type="checkbox" checked={filters.includeDescendants}
            onChange={event => change({ includeDescendants: event.target.checked })} />Include descendants</label> : null}
        </div>
        <form className="wf-history-popover-search" onSubmit={event => { event.preventDefault(); change({ search: search.trim() }); }}>
          <div className="wf-history-search-field"><StudioField label="Search recorded events"><StudioSearchInput aria-label="Search recorded events" maxLength={256} value={search} onChange={event => { onManualNavigation?.(); setSearch(event.target.value); }} placeholder="Event, execution or activity node" /></StudioField></div>
          <StudioButton type="submit">Search</StudioButton>
        </form>
      </div>
    </AnchoredPopover>

    {overviewContent ? (
      <AnchoredPopover
        anchorRef={overviewTriggerRef}
        open={overviewOpen}
        id={overviewPopoverId}
        role="dialog"
        aria-label="Run overview"
        className="wf-history-popover"
        minWidth={300}
        maxHeight={420}
        onDismiss={() => setOverviewOpen(false)}
        onKeyDown={event => {
          if (event.key === "Escape") {
            event.preventDefault();
            event.stopPropagation();
            setOverviewOpen(false);
            overviewTriggerRef.current?.focus();
          }
        }}
      >
        <div className="wf-history-overview-popover">{overviewContent}</div>
      </AnchoredPopover>
    ) : null}

    {hasActiveFilters ? (
      <div className="wf-history-active-filters" aria-label="Active timeline filters">
        {scopeLabel ? <button type="button" className="wf-history-filter-chip" onClick={() => change({ activityExecutionId: null, includeDescendants: false })}><span>{scopeLabel}{filters.includeDescendants ? " + descendants" : ""}</span><X size={11} aria-hidden="true" /></button> : null}
        {filters.search ? <button type="button" className="wf-history-filter-chip" onClick={() => { setSearch(""); change({ search: "" }); }}><span>“{filters.search}”</span><X size={11} aria-hidden="true" /></button> : null}
      </div>
    ) : null}

    {history.status === "stale" ? <p className="wf-history-status-strip" role="status">Showing last confirmed history</p> : null}
    {history.error ? <p className="wf-history-message" role="status"><span>{history.error}</span> <StudioButton type="button" size="sm" onClick={() => { onManualNavigation?.(); history.refresh(); }}>Retry history</StudioButton></p> : null}

    {outsideSelection ? (
      <aside className="wf-playback-selected-observation" aria-label="Selected recorded observation">
        <button
          type="button"
          className="wf-history-outside-btn"
          aria-pressed="true"
          data-history-event-id={outsideSelection.historyEventId}
          onClick={() => onSelectEvent(outsideSelection)}
        >
          <strong>{historyEventLabel(outsideSelection.name)}</strong>
          <span>{labelForEvent?.(outsideSelection) ?? "Recorded activity"} · #{outsideSelection.sequence} · {historyClock(outsideSelection.occurredAt)} · Not in this list</span>
        </button>
      </aside>
    ) : null}

    <AcceptedWorkflowChanges activities={activities} selectedActivityExecutionId={selectedActivityExecutionId} labelForActivity={labelForActivity ?? (() => "Activity")} />

    {pending ? <div className="wf-history-new" role="status"><StudioButton type="button" size="sm" onClick={revealNew}>{pending} new recorded events · Show</StudioButton>{history.bufferLimited ? <span>Load these events to continue live catch-up.</span> : null}</div> : null}

    {window ? <>
      <div className="wf-history-list-region" onScroll={event => { const element = event.currentTarget; if (followEnd && element.scrollHeight - element.scrollTop - element.clientHeight > 40) setFollowEnd(false); }}>
        {items.length ? <HistoryEventList unloadedAfterSequence={window.next ? window.snapshotUpperSequence : undefined} items={items} selectedEventId={selectedEventId} labelForEvent={labelForEvent} onSelect={event => { setFollowEnd(false); onSelectEvent(event); }} />
          : <p className="wf-history-empty">{filters.search ? "No matching events in this searched range." : "No recorded events in this range."}</p>}
        {window.next ? <StudioButton className="wf-history-more" type="button" size="sm" disabled={history.loading} onClick={() => { onManualNavigation?.(); history.loadMore(); }}>{filters.search ? "Continue searching recorded history" : "Load more history"}</StudioButton> : null}
        <div ref={end} />
      </div>
      <HistoryCoverage coverage={window.page.coverage} readAt={window.page.readAt} scopeComplete={window.page.scopeComplete} scopeLimitation={window.page.scopeLimitation} />
      <footer className="wf-history-footer">
        <span className="wf-history-count" title={`Recorded order · ${historyZone()} · Snapshot through #${window.snapshotUpperSequence}; searched through #${window.snapshotScannedThroughSequence}`}>
          {items.length} loaded{window.next ? " · more history not loaded" : ""}
        </span>
        {history.paused ? <span className="wf-history-paused-tag" role="status">Paused</span> : null}
      </footer>
    </> : history.status === "loading" ? <p className="wf-history-empty" role="status">Loading recorded history…</p> : null}
  </section>;
}
