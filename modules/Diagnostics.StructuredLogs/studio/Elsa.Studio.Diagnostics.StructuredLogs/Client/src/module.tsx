import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { formatStudioDate } from "@elsa-workflows/studio-sdk";
import { OverflowMenu, StudioButton, StudioCollectionToolbar, StudioPageHeader, StudioResizableColumnHeader, StudioSearchInput, StudioTimestamp, StudioToggleButton, StudioToolbarSelect, useStudioColumnWidths } from "@elsa-workflows/studio-ui";
import React, { useCallback, useEffect, useId, useMemo, useRef, useState } from "react";
import type { ElsaStudioModuleApi, StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { resolveBackendPath } from "@elsa-workflows/studio-sdk";
import { connectAnonymousLogStream } from "./anonymousLogStream";
import "./styles.css";

type StructuredLogLevel = "Trace" | "Debug" | "Information" | "Warning" | "Error" | "Critical";
type ConnectionStatus = "connecting" | "live" | "paused" | "disconnected" | "unavailable" | "unauthorized" | "failed";

interface StructuredLogProperty {
  name: string;
  value?: string | number | boolean | null;
}

interface StructuredLogScope {
  items?: StructuredLogProperty[];
  message?: string | null;
}

interface StructuredLogException {
  type?: string | null;
  message?: string | null;
  stackTrace?: string | null;
  inner?: StructuredLogException | null;
}

interface StructuredLogSource {
  id: string;
  displayName?: string | null;
  serviceName?: string | null;
  machineName?: string | null;
  processId?: number | null;
}

interface StructuredLogWireEntry {
  sequence?: number;
  timestamp?: string;
  level?: string | number;
  category?: string;
  eventId?: number | null;
  eventName?: string | null;
  message?: string;
  messageTemplate?: string | null;
  properties?: StructuredLogProperty[] | Record<string, unknown> | null;
  scopes?: StructuredLogScope[] | Record<string, unknown> | null;
  exception?: StructuredLogException | null;
  sourceId?: string | null;
}

interface DroppedEntriesSignal {
  droppedCount?: number;
  count?: number;
  since?: string;
}

interface StructuredLogFilters {
  minLevel: StructuredLogLevel | "";
  sourceId: string;
  category: string;
}

export interface StructuredLogEntry {
  id: string;
  sequence: number;
  timestamp: string;
  level: StructuredLogLevel;
  category: string;
  eventId: number | null;
  eventName: string | null;
  message: string;
  messageTemplate: string | null;
  properties: StructuredLogProperty[];
  scopes: StructuredLogScope[];
  exception: StructuredLogException | null;
  sourceId: string | null;
  raw: StructuredLogWireEntry;
}

interface AppendStructuredLogResult {
  rows: StructuredLogEntry[];
  discarded: number;
}

const structuredLogsEndpointPrefix = "/_elsa/studio/diagnostics/structured-logs";
const structuredLogsRecentLimit = 2_000;
const maxStructuredLogRows = 2_000;
const defaultFilters: StructuredLogFilters = {
  minLevel: "Information",
  sourceId: "",
  category: ""
};
const autoScrollStorageKey = "elsa-studio-structured-logs-autoscroll";
const wrapStorageKey = "elsa-studio-structured-logs-wrap";
const compactStorageKey = "elsa-studio-structured-logs-compact";
const levelOrder: StructuredLogLevel[] = ["Trace", "Debug", "Information", "Warning", "Error", "Critical"];

let moduleApi: ElsaStudioModuleApi;

export function register(api: ElsaStudioModuleApi) {
  moduleApi = api;

  api.navigation.add({
    id: "structured-logs", requiresBackend:[{id:"elsa.api.structured-logs",contractVersion:"1"}],
    requiresPermission: "diagnostics/structured-logs:read",
    label: "Structured logs",
    description: "Search the application logs, or follow them live.",
    path: "/diagnostics/structured-logs",
    order: 860,
    parentId: "diagnostics"
  });

  api.routes.add({
    id: "structured-logs", requiresBackend:[{id:"elsa.api.structured-logs",contractVersion:"1"}],
    label: "Structured logs",
    path: "/diagnostics/structured-logs",
    component: StructuredLogsPage
  });

  api.panels.add({
    id: "structured-logs", requiresBackend:[{id:"elsa.api.structured-logs",contractVersion:"1"}],
    title: "Structured Logs",
    order: 1_010,
    component: StructuredLogsPanel
  });
}

export function StructuredLogsPanel() {

  const state = useStructuredLogs({ includeInspector: false });

  return (
    <section className="structured-logs-panel">
      <StructuredLogsHeader state={state} compactControls />
      <StructuredLogRows state={state} panelMode />
    </section>
  );
}

export function StructuredLogsPage() {

  const state = useStructuredLogs({ includeInspector: true });
  const selectedEntry = state.rows.find(row => row.id === state.selectedEntryId) ?? null;

  return (
    <section className="studio-page structured-logs-page">
      <StructuredLogsHeader state={state} />
      <div className={selectedEntry ? "structured-logs-workbench" : "structured-logs-workbench no-selection"}>
        <StructuredLogRows state={state} />
        {selectedEntry ? <StructuredLogInspector entry={selectedEntry} sources={state.sources} onClose={() => state.setSelectedEntryId(null)} /> : null}
      </div>
    </section>
  );
}

function useStructuredLogs({ includeInspector }: { includeInspector: boolean }) {
  const [filters, setFilters] = useState<StructuredLogFilters>(defaultFilters);
  const [sources, setSources] = useState<StructuredLogSource[]>([]);
  const [rows, setRows] = useState<StructuredLogEntry[]>([]);
  const [selectedEntryId, setSelectedEntryId] = useState<string | null>(null);
  const [status, setStatus] = useState<ConnectionStatus>("connecting");
  const [detail, setDetail] = useState("Connecting to structured logs.");
  const [recentFailure, setRecentFailure] = useState<ReturnType<typeof classifyStructuredLogError> | null>(null);
  const [paused, setPaused] = useState(false);
  const [bufferedRows, setBufferedRows] = useState<StructuredLogEntry[]>([]);
  const [queuedCount, setQueuedCount] = useState(0);
  const [upstreamDroppedCount, setUpstreamDroppedCount] = useState(0);
  const [localDiscardedCount, setLocalDiscardedCount] = useState(0);
  const [autoScroll, setAutoScroll] = useState(getInitialBoolean(autoScrollStorageKey, true));
  const [wrapMessages, setWrapMessages] = useState(getInitialBoolean(wrapStorageKey, true));
  const [compact, setCompact] = useState(getInitialBoolean(compactStorageKey, !includeInspector));
  const viewportRef = useRef<HTMLDivElement>(null);
  const categoryInputRef = useRef<HTMLInputElement>(null);
  const levelSelectRef = useRef<HTMLSelectElement>(null);
  const resetFilters = useCallback(() => {
    setFilters(defaultFilters);
    (categoryInputRef.current ?? levelSelectRef.current)?.focus();
  }, []);
  const pausedRef = useRef(paused);

  useEffect(() => {
    pausedRef.current = paused;
  }, [paused]);

  const addEntries = useCallback((entries: StructuredLogEntry[]) => {
    if (entries.length === 0)
      return;

    if (pausedRef.current) {
      setBufferedRows(current => appendStructuredLogEntries(current, entries).rows);
      setQueuedCount(current => current + entries.length);
      return;
    }

    setRows(current => {
      const next = appendStructuredLogEntries(current, entries);
      if (next.discarded > 0) {
        setLocalDiscardedCount(count => count + next.discarded);
      }
      return next.rows;
    });
  }, []);

  useEffect(() => {
    setStoredBoolean(autoScrollStorageKey, autoScroll);
  }, [autoScroll]);

  useEffect(() => {
    setStoredBoolean(wrapStorageKey, wrapMessages);
  }, [wrapMessages]);

  useEffect(() => {
    setStoredBoolean(compactStorageKey, compact);
  }, [compact]);

  useEffect(() => {
    if (!autoScroll || paused)
      return;

    const viewport = viewportRef.current;
    if (viewport) {
      viewport.scrollTop = viewport.scrollHeight;
    }
  }, [autoScroll, paused, rows]);

  useEffect(() => {
    let cancelled = false;
    setStatus("connecting");
    setDetail("Loading structured log sources.");

    async function loadSources() {
      try {
        const response = await moduleApi.backend.http.getJson<StructuredLogSource[]>(`${structuredLogsEndpointPrefix}/sources`);
        if (!cancelled) {
          setSources(response.sort(compareStructuredLogSources));
        }
      } catch (error) {
        if (!cancelled) {
          const classified = classifyStructuredLogError(error);
          setStatus(classified.status);
          setDetail(classified.message);
          setSources([]);
        }
      }
    }

    void loadSources();
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    let cancelled = false;
    let closeStream: (() => void) | undefined;

    setRows([]);
    setSelectedEntryId(null);
    setBufferedRows([]);
    setQueuedCount(0);
    setUpstreamDroppedCount(0);
    setLocalDiscardedCount(0);
    setRecentFailure(null);
    setStatus("connecting");
    setDetail("Loading recent structured logs.");

    async function loadRecent() {
      try {
        const response = await moduleApi.backend.http.getJson<StructuredLogWireEntry[]>(createRecentPath(filters));
        if (!cancelled) {
          setRows(response.map(normalizeStructuredLogEntry).sort(compareStructuredLogEntries).slice(-maxStructuredLogRows));
        }
      } catch (error) {
        if (!cancelled) {
          const classified = classifyStructuredLogError(error);
          setRecentFailure(classified);
        }
      }
    }

    function connect() {
      const context = moduleApi.backend;
      const opened = () => {
        if (cancelled) return;
        setStatus(pausedRef.current ? "paused" : "live");
        setDetail("Live structured log stream connected.");
      };
      const received = (event: Event) => {
        if (cancelled) return;
        if (event.type === "entry") addEntries([normalizeStructuredLogEntry(parseSseJson<StructuredLogWireEntry>(event))]);
        else if (event.type === "dropped") {
          const dropped = parseSseJson<DroppedEntriesSignal>(event);
          setUpstreamDroppedCount(current => current + (dropped.droppedCount ?? dropped.count ?? 0));
        }
      };
      const failed = () => {
        if (cancelled) return;
        setStatus("disconnected");
        setDetail("Live stream disconnected. The browser will retry automatically.");
      };
      const url = createStreamUrl(context, filters);
      if (context.accessTokenFactory) {
        const eventSource = new EventSource(url, { withCredentials: true });
        closeStream = () => eventSource.close();
        eventSource.onopen = opened;
        eventSource.addEventListener("entry", received);
        eventSource.addEventListener("dropped", received);
        eventSource.onerror = failed;
      } else if (context.http.requestResponse) {
        closeStream = connectAnonymousLogStream(init => context.http.requestResponse!(url, init), opened, received, failed);
      } else {
        setStatus("unavailable");
        setDetail("Anonymous live streaming requires a streaming-capable backend transport. Recent logs remain available.");
      }
    }

    void loadRecent().then(() => {
      if (!cancelled) {
        connect();
      }
    });

    return () => {
      cancelled = true;
      closeStream?.();
    };
  }, [addEntries, filters]);

  function togglePaused() {
    setPaused(current => {
      const next = !current;
      if (current && bufferedRows.length > 0) {
        const appendResult = appendStructuredLogEntries(rows, bufferedRows);
        setRows(appendResult.rows);
        if (appendResult.discarded > 0) {
          setLocalDiscardedCount(count => count + appendResult.discarded);
        }
        setBufferedRows([]);
        setQueuedCount(0);
      }
      setStatus(next ? "paused" : "live");
      return next;
    });
  }

  function clear() {
    setRows([]);
    setSelectedEntryId(null);
    setBufferedRows([]);
    setQueuedCount(0);
    setLocalDiscardedCount(0);
  }

  async function copyRows(targetRows: StructuredLogEntry[]) {
    const text = targetRows.map(formatStructuredLogCopyLine).join("\n");
    if (!text)
      return;

    await navigator.clipboard?.writeText(text);
  }

  async function copyMessage(entry: StructuredLogEntry) {
    if (!entry.message)
      return;

    await navigator.clipboard?.writeText(entry.message);
  }

  function downloadRows(targetRows: StructuredLogEntry[]) {
    if (targetRows.length === 0 || typeof document === "undefined")
      return;

    const blob = new Blob([createStructuredLogExportContent(targetRows)], { type: "application/x-ndjson;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = createStructuredLogExportFilename();
    link.rel = "noopener";
    document.body.appendChild(link);
    link.click();
    link.remove();
    window.setTimeout(() => URL.revokeObjectURL(url), 0);
  }

  return {
    filters,
    setFilters,
    resetFilters,
    categoryInputRef,
    levelSelectRef,
    sources,
    rows,
    selectedEntryId,
    setSelectedEntryId,
    status: recentFailure?.status ?? status,
    detail: recentFailure?.message ?? detail,
    paused,
    togglePaused,
    queuedCount,
    upstreamDroppedCount,
    localDiscardedCount,
    autoScroll,
    setAutoScroll,
    wrapMessages,
    setWrapMessages,
    compact,
    setCompact,
    viewportRef,
    clear,
    copyRows,
    copyMessage,
    downloadRows
  };
}

type StructuredLogsState = ReturnType<typeof useStructuredLogs>;

function StructuredLogsHeader({ state, compactControls = false }: { state: StructuredLogsState; compactControls?: boolean }) {
  const categoryId = useId();
  const statusLabel = getConnectionStatusLabel(state.status);
  const selectedRows = state.selectedEntryId ? state.rows.filter(row => row.id === state.selectedEntryId) : [];
  const levelOptions = useMemo(() => levelOrder.map(level => ({ value: level, label: level })), []);
  const sourceOptions = useMemo(() => state.sources.map(source => ({ value: source.id, label: formatStructuredLogSourceLabel(source) })), [state.sources]);

  return (
    <div className="structured-logs-chrome">
      <StudioPageHeader
        compact={compactControls}
        headingLevel={2}
        title="Structured logs"
        description={state.queuedCount > 0 ? `${state.queuedCount} buffered while paused` : state.detail}
        actions={
          <span className="structured-logs-connection">
            <span className={`structured-logs-status ${state.status}`} aria-hidden="true" />
            {statusLabel}
            {state.upstreamDroppedCount > 0 ? ` · ${state.upstreamDroppedCount} dropped upstream` : null}
            {state.localDiscardedCount > 0 ? ` · ${state.localDiscardedCount} discarded locally` : null}
          </span>
        }
      />
      <StudioCollectionToolbar className="structured-logs-toolbar" role="search" aria-label="Structured log filters">
        <div className="studio-collection-toolbar-start structured-logs-toolbar-group">
          <StudioToolbarSelect
            className="structured-logs-filter"
            label="Minimum log level"
            selectRef={state.levelSelectRef}
            value={state.filters.minLevel}
            allLabel="All levels"
            options={levelOptions}
            onChange={value => state.setFilters({ ...state.filters, minLevel: value as StructuredLogFilters["minLevel"] })}
          />
          <StudioToolbarSelect
            className="structured-logs-filter"
            label="Source"
            value={state.filters.sourceId}
            allLabel="All sources"
            options={sourceOptions}
            onChange={value => state.setFilters({ ...state.filters, sourceId: value })}
          />
          {!compactControls ? (
            <div className="structured-logs-category-search">
              <label htmlFor={categoryId} className="structured-logs-sr-label">Filter by category</label>
              <StudioSearchInput
                id={categoryId}
                ref={state.categoryInputRef}
                aria-label="Filter by category"
                placeholder="Filter by category"
                value={state.filters.category}
                onChange={event => state.setFilters({ ...state.filters, category: event.target.value })}
              />
            </div>
          ) : null}
        </div>
        <div className="studio-collection-toolbar-end structured-logs-toolbar-group">
          <StudioToggleButton pressed={state.paused} onClick={state.togglePaused}>Pause</StudioToggleButton>
          <StudioToggleButton pressed={state.autoScroll} onClick={() => state.setAutoScroll(current => !current)}>Autoscroll</StudioToggleButton>
          {!compactControls ? (
            <>
              <StudioToggleButton pressed={state.wrapMessages} onClick={() => state.setWrapMessages(current => !current)}>Wrap</StudioToggleButton>
              <StudioToggleButton pressed={state.compact} onClick={() => state.setCompact(current => !current)}>Compact</StudioToggleButton>
            </>
          ) : null}
          <OverflowMenu size="md" ariaLabel="More structured log actions" items={[
            ...(compactControls ? [] : [
              { id: "copy-selected", label: "Copy selected", onSelect: () => void state.copyRows(selectedRows), disabled: selectedRows.length === 0 },
              { id: "copy-visible", label: "Copy visible", onSelect: () => void state.copyRows(state.rows) }
            ]),
            { id: "download", label: compactControls ? "Download" : "Download visible", onSelect: () => state.downloadRows(state.rows), disabled: state.rows.length === 0 },
            { id: "clear", label: "Clear", onSelect: state.clear }
          ]} />
        </div>
      </StudioCollectionToolbar>
    </div>
  );
}

/** Owns the column widths, so that dragging a column doesn't render the rows again. */
function StructuredLogTable({ className, viewportRef, children }: { className: string; viewportRef: React.Ref<HTMLDivElement>; children: React.ReactNode }) {
  const columns = useStudioColumnWidths("structured-logs", { time: 152, level: 84, source: 80, category: 124 });
  return (
    <div className={className} style={columns.style} ref={viewportRef} role="table" aria-label="Structured logs">
      <div className="structured-logs-grid-header" role="row">
        <StudioResizableColumnHeader columns={columns} id="time" label="Time" />
        <StudioResizableColumnHeader columns={columns} id="level" label="Level" />
        <StudioResizableColumnHeader columns={columns} id="source" label="Source" />
        <StudioResizableColumnHeader columns={columns} id="category" label="Category" />
        <span role="columnheader">Message</span>
        <span role="columnheader" aria-label="Actions" />
      </div>
      {children}
    </div>
  );
}

function StructuredLogRows({ state, panelMode = false }: { state: StructuredLogsState; panelMode?: boolean }) {
  useStudioTimeZone();
  const ready = state.status === "live" || state.status === "paused";
  const hasActiveFilters = Boolean(state.filters.sourceId || state.filters.category.trim() || (state.filters.minLevel && state.filters.minLevel !== defaultFilters.minLevel));
  const noMatches = ready && hasActiveFilters;
  const rowClassName = [
    "structured-logs-rows",
    state.wrapMessages ? "wrap" : "",
    state.compact ? "compact" : "",
    panelMode ? "panel-mode" : ""
  ].filter(Boolean).join(" ");

  return (
    <StructuredLogTable className={rowClassName} viewportRef={state.viewportRef}>
      {state.rows.length === 0 ? (
        <div className="structured-logs-empty" role="row">
          <span role="cell" aria-colspan={6} className="structured-logs-empty-content">
            <span>{ready ? noMatches ? "No logs match these filters." : "No structured logs received yet." : state.detail}</span>
            {noMatches ? <StudioButton type="button" onClick={state.resetFilters}>Reset filters</StudioButton> : null}
          </span>
        </div>
      ) : null}
      {state.rows.map(row => (
        <div
          className={row.id === state.selectedEntryId ? "structured-log-row selected" : "structured-log-row"}
          onClick={() => state.setSelectedEntryId(row.id)}
          onKeyDown={event => handleStructuredLogRowKeyDown(event, () => state.setSelectedEntryId(row.id))}
          role="row"
          tabIndex={0}
          aria-label={`Select ${row.level} structured log from ${row.category}`}
          key={row.id}
        >
          <span role="cell"><StudioTimestamp value={row.timestamp} format="time" /></span>
          <LevelChip level={row.level} />
          <span role="cell" className="structured-log-source" title={row.sourceId ?? undefined}><span className="structured-log-metadata-label" aria-hidden="true">Source:</span>{row.sourceId ?? "local"}</span>
          <span role="cell" className="structured-log-category" title={row.category}><span className="structured-log-metadata-label" aria-hidden="true">Category:</span>{row.category}</span>
          <span className="structured-log-message" role="cell" title={state.wrapMessages ? undefined : row.message}>
            {row.exception ? <strong title={row.exception.message ?? undefined}>Exception</strong> : null}
            {row.message}
          </span>
          <span role="cell" className="structured-log-actions">
            <button
              type="button"
              className="structured-log-copy-message"
              onClick={event => {
                event.stopPropagation();
                void state.copyMessage(row);
              }}
              aria-label={`Copy structured log message from ${row.category}`}
              title="Copy message">
              <span aria-hidden="true" />
            </button>
          </span>
        </div>
      ))}
    </StructuredLogTable>
  );
}

function StructuredLogInspector({ entry, sources, onClose }: { entry: StructuredLogEntry; sources: StructuredLogSource[]; onClose(): void }) {
  useStudioTimeZone();
  const source = sources.find(candidate => candidate.id === entry.sourceId);

  return (
    <aside className="structured-log-inspector" aria-label="Structured log details">
      <header>
        <div>
          <span>{entry.level} · <StudioTimestamp value={entry.timestamp} format="time" /></span>
          <h3 title={entry.category}>{entry.category}</h3>
        </div>
        <button type="button" onClick={onClose} aria-label="Close structured log details">Close</button>
      </header>

      <section>
        <h4>Message</h4>
        <p>{entry.message}</p>
        {entry.messageTemplate ? <pre>{entry.messageTemplate}</pre> : null}
      </section>

      <section>
        <h4>Metadata</h4>
        <dl>
          <DetailRow name="Sequence" value={String(entry.sequence)} />
          <dt>Timestamp</dt><dd><StudioTimestamp value={entry.timestamp} format="date-time" /></dd>
          <DetailRow name="Source" value={source ? formatStructuredLogSourceLabel(source) : entry.sourceId} />
          <DetailRow name="Source ID" value={entry.sourceId} />
          <DetailRow name="Category" value={entry.category} />
          <DetailRow name="Event ID" value={entry.eventId == null ? null : String(entry.eventId)} />
          <DetailRow name="Event name" value={entry.eventName} />
        </dl>
      </section>

      {entry.properties.length > 0 ? (
        <section>
          <h4>Properties</h4>
          <dl>{entry.properties.map(property => <DetailRow name={property.name} value={formatStructuredValue(property.value)} key={property.name} />)}</dl>
        </section>
      ) : null}

      {entry.scopes.length > 0 ? (
        <section>
          <h4>Scopes</h4>
          {entry.scopes.map((scope, index) => (
            <dl key={index}>
              {scope.items?.map(item => <DetailRow name={item.name} value={formatStructuredValue(item.value)} key={item.name} />)}
              {scope.message ? <DetailRow name="Scope" value={scope.message} /> : null}
            </dl>
          ))}
        </section>
      ) : null}

      {entry.exception ? (
        <section>
          <h4>Exception</h4>
          <dl>
            <DetailRow name="Type" value={entry.exception.type} />
            <DetailRow name="Message" value={entry.exception.message} />
          </dl>
          {entry.exception.stackTrace ? <pre>{entry.exception.stackTrace}</pre> : null}
        </section>
      ) : null}

      <section>
        <h4>Raw JSON</h4>
        <pre>{JSON.stringify(entry.raw, null, 2)}</pre>
      </section>
    </aside>
  );
}

function LevelChip({ level }: { level: StructuredLogLevel }) {
  return <span role="cell" className="structured-log-level" data-level={level.toLowerCase()}>{level}</span>;
}

function handleStructuredLogRowKeyDown(event: React.KeyboardEvent<HTMLDivElement>, selectRow: () => void) {
  if (event.target !== event.currentTarget) {
    return;
  }
  if (event.key !== "Enter" && event.key !== " ") {
    return;
  }

  event.preventDefault();
  selectRow();
}

function DetailRow({ name, value }: { name: string; value?: string | null }) {

  if (!value)
    return null;

  return (
    <>
      <dt>{name}</dt>
      <dd>{value}</dd>
    </>
  );
}

export function createRecentPath(filters: StructuredLogFilters, take = structuredLogsRecentLimit) {
  const query = createStructuredLogQuery(filters);
  query.set("take", String(take));
  return `${structuredLogsEndpointPrefix}/recent?${query}`;
}

export function createStreamUrl(context: StudioEndpointContext, filters: StructuredLogFilters) {
  const query = createStructuredLogQuery(filters);
  const queryString = query.toString();
  const suffix = queryString ? `?${queryString}` : "";
  return new URL(resolveBackendPath(context.baseUrl,`${structuredLogsEndpointPrefix}/stream${suffix}`), context.baseUrl).toString();
}

export function appendStructuredLogEntries(current: StructuredLogEntry[], entries: StructuredLogEntry[]): AppendStructuredLogResult {
  const byId = new Map(current.map(entry => [entry.id, entry]));
  for (const entry of entries) {
    byId.set(entry.id, entry);
  }

  const rows = [...byId.values()].sort(compareStructuredLogEntries);
  const discarded = Math.max(0, rows.length - maxStructuredLogRows);
  return {
    rows: rows.slice(-maxStructuredLogRows),
    discarded
  };
}

export function normalizeStructuredLogEntry(entry: StructuredLogWireEntry): StructuredLogEntry {
  const sequence = Number(entry.sequence ?? Date.now());
  return {
    id: String(sequence),
    sequence,
    timestamp: entry.timestamp ?? new Date().toISOString(),
    level: normalizeLogLevel(entry.level),
    category: entry.category ?? "Unknown",
    eventId: entry.eventId ?? null,
    eventName: entry.eventName ?? null,
    message: entry.message ?? "",
    messageTemplate: entry.messageTemplate ?? null,
    properties: normalizeLogProperties(entry.properties),
    scopes: normalizeLogScopes(entry.scopes),
    exception: entry.exception ?? null,
    sourceId: entry.sourceId ?? null,
    raw: entry
  };
}

export function normalizeLogLevel(level: StructuredLogWireEntry["level"]): StructuredLogLevel {
  if (typeof level === "number") {
    return levelOrder[level] ?? "Information";
  }

  const normalized = levelOrder.find(candidate => candidate.toLowerCase() === String(level ?? "").toLowerCase());
  return normalized ?? "Information";
}

export function formatStructuredLogSourceLabel(source: StructuredLogSource): string {
  const name = source.displayName || source.serviceName || source.id;
  if (source.machineName && source.processId) {
    return `${name} · ${source.machineName}:${source.processId}`;
  }

  return name;
}

export function classifyStructuredLogError(error: unknown): { status: ConnectionStatus; message: string } {
  const message = error instanceof Error ? error.message : String(error);
  if (/\b401\b|\b403\b/i.test(message)) {
    return { status: "unauthorized", message: "You do not have permission to view structured logs." };
  }

  if (/\b404\b/i.test(message)) {
    return { status: "unavailable", message: "Structured logs are not available on this backend." };
  }

  return { status: "failed", message: `Structured logs failed: ${message}` };
}

export function compareStructuredLogEntries(left: StructuredLogEntry, right: StructuredLogEntry) {
  if (left.sequence !== right.sequence) {
    return left.sequence - right.sequence;
  }

  return Date.parse(left.timestamp) - Date.parse(right.timestamp);
}

export function createStructuredLogExportContent(rows: StructuredLogEntry[]) {
  return rows.map(row => JSON.stringify({
    sequence: row.sequence,
    timestamp: row.timestamp,
    level: row.level,
    sourceId: row.sourceId,
    category: row.category,
    eventId: row.eventId,
    eventName: row.eventName,
    message: row.message,
    messageTemplate: row.messageTemplate,
    properties: row.properties,
    scopes: row.scopes,
    exception: row.exception,
    raw: row.raw
  })).join("\n");
}

export function createStructuredLogExportFilename(date = new Date()) {
  const stamp = date.toISOString().replace(/\.\d{3}Z$/, "Z").replace(/[:.]/g, "-");
  return `structured-logs-${stamp}.jsonl`;
}

function createStructuredLogQuery(filters: StructuredLogFilters) {
  const query = new URLSearchParams();
  if (filters.minLevel) {
    query.set("minLevel", filters.minLevel);
  }
  if (filters.category.trim()) {
    query.set("category", filters.category.trim());
  }
  if (filters.sourceId) {
    query.set("source", filters.sourceId);
  }
  return query;
}

function normalizeLogProperties(value: StructuredLogWireEntry["properties"]): StructuredLogProperty[] {
  if (!value)
    return [];

  if (Array.isArray(value)) {
    return value.map(item => ({ name: item.name, value: item.value == null ? null : String(item.value) }));
  }

  return Object.entries(value).map(([name, propertyValue]) => ({ name, value: propertyValue == null ? null : String(propertyValue) }));
}

function normalizeLogScopes(value: StructuredLogWireEntry["scopes"]): StructuredLogScope[] {
  if (!value)
    return [];

  if (Array.isArray(value)) {
    return value.map(scope => ({
      message: scope.message ?? null,
      items: normalizeLogProperties(scope.items ?? [])
    }));
  }

  return [{ items: normalizeLogProperties(value) }];
}

function parseSseJson<T>(event: Event): T {
  return JSON.parse((event as MessageEvent<string>).data) as T;
}

function compareStructuredLogSources(left: StructuredLogSource, right: StructuredLogSource) {
  return formatStructuredLogSourceLabel(left).localeCompare(formatStructuredLogSourceLabel(right));
}

function getConnectionStatusLabel(status: ConnectionStatus) {
  if (status === "live")
    return "live";
  if (status === "paused")
    return "paused";
  if (status === "connecting")
    return "connecting";
  if (status === "unavailable")
    return "unavailable";
  if (status === "unauthorized")
    return "unauthorized";
  if (status === "failed")
    return "failed";
  return "reconnecting";
}

function formatStructuredValue(value: unknown) {
  if (value == null)
    return null;

  if (typeof value === "string")
    return value;

  return JSON.stringify(value);
}

function formatStructuredLogCopyLine(entry: StructuredLogEntry) {
  return `${entry.timestamp} ${entry.level} ${entry.category} ${entry.message}`;
}

function getInitialBoolean(storageKey: string, fallback: boolean) {
  if (typeof window === "undefined" || typeof window.localStorage?.getItem !== "function") {
    return fallback;
  }

  try {
    const value = window.localStorage.getItem(storageKey);
    return value === null ? fallback : value === "true";
  } catch {
    return fallback;
  }
}

function setStoredBoolean(storageKey: string, value: boolean) {
  if (typeof window === "undefined" || typeof window.localStorage?.setItem !== "function") {
    return;
  }

  try {
    window.localStorage.setItem(storageKey, String(value));
  } catch {
    // Storage may be unavailable in privacy-restricted or test browser contexts.
  }
}
