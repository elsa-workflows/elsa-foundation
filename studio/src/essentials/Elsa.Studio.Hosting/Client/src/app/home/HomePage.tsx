import { StudioPageHeader, StudioButton, StudioDialog, StudioSearchInput } from "@elsa-workflows/studio-ui";
import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { House, Plus } from "lucide-react";
import {
  isHomeWidgetFeatureEnabled,
  useAuthSession,
  useMay,
  usePermissions,
  type ElsaStudioModuleApi,
  type StudioDashboardWidgetContribution
} from "@elsa-workflows/studio-sdk";
import {
  HomeLayoutStore,
  createHomeLayoutScope,
  homeLayoutPermissions,
  reconcileHomeLayout,
  type HomeLayoutDocument,
  type HomeWidgetLayoutEntry
} from "./homeLayout";
import { NavigationLink } from "../navigation/NavigationLink";
import { WidgetFrame } from "./WidgetFrame";
import { clearDashboardWidgetCache, retainDashboardWidgetCache } from "./useHomeWidget";
import "./home.css";

const homeRefreshIntervals = [
  { label: "Off", delay: 0 },
  { label: "1 minute", delay: 60_000 },
  { label: "5 minutes", delay: 300_000 },
  { label: "15 minutes", delay: 900_000 },
  { label: "30 minutes", delay: 1_800_000 }
] as const;

/** The shell's Home at `/`: a grid the user arranges, with the widgets that modules contribute. */
export function HomePage({ api, navigate }: { api: ElsaStudioModuleApi; navigate(path: string): void }) {
  const session = useAuthSession();
  const permissions = usePermissions();
  const may = useMay();
  const registered = useMemo(() => api.homeWidgets.list(), [api]);
  // Every installed widget, including those the backend, a feature gate or a permission keeps off this Home.
  const contributedCount = useMemo(() => api.homeWidgets.compose({ includeUnavailable: true, includeHidden: true }).length, [api]);
  const enabledFeatures = api.runtime.enabledFeatures;
  const available = useMemo(
    () => registered.filter(widget =>
      isHomeWidgetFeatureEnabled(widget, enabledFeatures) &&
      (!widget.permissions?.length || permissions.hasAll(widget.permissions))),
    [enabledFeatures, permissions, registered]
  );
  const scope = useMemo(() => createHomeLayoutScope(api, session), [api, session]);
  const cacheScopeKey = useMemo(() => JSON.stringify(scope), [scope]);
  const store = useMemo(() => new HomeLayoutStore(api, scope), [api, scope]);
  const pinnedWidgetIds = useMemo(() => api.runtime.dashboard?.pinnedWidgetIds ?? [], [api]);
  const canSaveDefault = permissions.has(homeLayoutPermissions.manageDefaults);
  const [document, setDocument] = useState<HomeLayoutDocument | null>(null);
  const [preferenceError, setPreferenceError] = useState<string | null>(null);
  const [editing, setEditing] = useState(false);
  const [pickerOpen, setPickerOpen] = useState(false);
  const [pickerQuery, setPickerQuery] = useState("");
  const [liveMessage, setLiveMessage] = useState("");
  const [moveFocus, setMoveFocus] = useState<{ id: string; label: string } | null>(null);
  const pageRef = useRef<HTMLElement>(null);
  const pickerSearchRef = useRef<HTMLInputElement>(null);
  const closePicker = useCallback(() => { setPickerOpen(false); setPickerQuery(""); }, []);
  const [refreshVersion, setRefreshVersion] = useState(0);
  const [refreshIntervalMs, setRefreshIntervalMs] = useState(api.runtime.dashboard?.defaultRefreshIntervalMs ?? 300_000);
  const [active, setActive] = useState(!globalThis.document.hidden);
  const [loadingWidgets, setLoadingWidgets] = useState(0);
  const trackWidgetLoading = useCallback(() => { setLoadingWidgets(count => count + 1); return () => setLoadingWidgets(count => count - 1); }, []);
  const [completedWidgetIds, setCompletedWidgetIds] = useState<ReadonlySet<string>>(() => new Set());
  const markComplete = useCallback((id: string) => setCompletedWidgetIds(current => current.has(id) ? current : new Set([...current, id])), []);
  const [failedWidgetIds, setFailedWidgetIds] = useState<ReadonlySet<string>>(() => new Set());
  const markFailed = useCallback((id: string, failed: boolean) => setFailedWidgetIds(current => {
    if (current.has(id) === failed) return current;
    const next = new Set(current);
    if (failed) next.add(id); else next.delete(id);
    return next;
  }), []);
  const editButtonRef = useRef<HTMLButtonElement>(null);
  // The button that ends editing disappears with it, and would take the keyboard focus along.
  useEffect(() => editing ? () => editButtonRef.current?.focus() : undefined, [editing]);
  const widgetSettings = useMemo(() => {
    const contributions = new Map(available.map(widget => [widget.id, widget]));
    return new Map((document?.value.widgets ?? []).flatMap(entry => {
      const widget = contributions.get(entry.id);
      return widget ? [[entry.id, resolveWidgetSettings(widget.settings?.defaults, entry.options)] as const] : [];
    }));
  }, [available, document]);

  useEffect(() => {
    let live = true;
    setDocument(null);
    setPreferenceError(null);
    void store.load().then(value => {
      if (!live) return;
      setDocument({ ...value, value: reconcileHomeLayout(value.value, available) });
    }).catch(() => { if (live) setPreferenceError("Home layout could not be loaded."); });
    return () => { live = false; };
  }, [available, store]);

  useEffect(() => {
    const changed = () => setActive(!globalThis.document.hidden);
    globalThis.document.addEventListener("visibilitychange", changed);
    return () => globalThis.document.removeEventListener("visibilitychange", changed);
  }, []);
  useEffect(() => () => clearDashboardWidgetCache(cacheScopeKey), [cacheScopeKey]);
  useEffect(() => retainDashboardWidgetCache(cacheScopeKey, new Set(available.map(widget => widget.id))), [available, cacheScopeKey]);
  useEffect(() => {
    if (!document || completedWidgetIds.size === 0) return;
    const hide = new Set(document.value.widgets
      .filter(item => completedWidgetIds.has(item.id) && item.visible && item.options?.keepVisible !== true)
      .map(item => item.id));
    if (hide.size === 0) return;
    const next = {
      ...document,
      source: "user" as const,
      value: {
        widgets: document.value.widgets.map(item => hide.has(item.id)
          ? { ...item, visible: false, options: { ...item.options, autoHidden: true } }
          : item)
      }
    };
    setDocument(next);
    void store.save(next).catch(() => setPreferenceError("Home layout could not be saved."));
  }, [completedWidgetIds, document, store]);
  useEffect(() => {
    if (!moveFocus) return;
    const root = pageRef.current ?? globalThis.document;
    const button = root.querySelector<HTMLButtonElement>(
      `[data-widget-id="${moveFocus.id}"] button[aria-label="${moveFocus.label}"]`
    );
    button?.focus();
  }, [moveFocus]);

  if (!document) return <section className="studio-page home-page">
    <StudioPageHeader headingLevel={2} title="Home" />
    <div role="status">Loading Home layout…</div>
  </section>;

  const known = new Map(available.map(widget => [widget.id, widget]));
  const update = (mutate: (value: HomeLayoutDocument["value"]) => HomeLayoutDocument["value"]) => {
    const next = { ...document, source: "user" as const, value: mutate(document.value) };
    setDocument(next);
    setPreferenceError(null);
    void store.save(next).then(saved => setDocument(current => current === next ? saved : current)).catch(() => setPreferenceError("Home layout could not be saved."));
  };
  const visible = document.value.widgets.filter(entry => entry.visible && known.has(entry.id));
  // An open checklist already says what to do next; one that failed to load does not.
  const checklistOpen = visible.some(entry => known.get(entry.id)?.isComplete && !completedWidgetIds.has(entry.id) && !failedWidgetIds.has(entry.id));
  const homeActions = checklistOpen ? [] : api.homeActions.list()
    .filter(action => isHomeWidgetFeatureEnabled(action, enabledFeatures) && (!action.requiresPermission || may(action.requiresPermission)))
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500));
  const hidden = document.value.widgets.filter(entry => !entry.visible && known.has(entry.id));
  const missing = available.filter(widget => !document.value.widgets.some(entry => entry.id === widget.id));
  const patchEntry = (id: string, patch: Partial<HomeWidgetLayoutEntry>) =>
    update(value => ({ widgets: value.widgets.map(entry => entry.id === id ? { ...entry, ...patch } : entry) }));
  const move = (id: string, delta: -1 | 1) => update(value => {
    const widgets = [...value.widgets];
    const visibleIndexes = widgets.flatMap((entry, index) => entry.visible && known.has(entry.id) ? [index] : []);
    const fromIndex = widgets.findIndex(entry => entry.id === id);
    const from = visibleIndexes.indexOf(fromIndex);
    const to = Math.max(0, Math.min(visibleIndexes.length - 1, from + delta));
    if (from >= 0 && from !== to) {
      const toIndex = visibleIndexes[to];
      [widgets[fromIndex], widgets[toIndex]] = [widgets[toIndex], widgets[fromIndex]];
    }
    const title = known.get(id)?.title ?? id;
    const visibleAfter = widgets.filter(entry => entry.visible && known.has(entry.id));
    const position = visibleAfter.findIndex(entry => entry.id === id) + 1;
    if (from >= 0 && from !== to && position > 0) {
      setLiveMessage(`${title} moved to position ${position} of ${visibleAfter.length}`);
      setMoveFocus({ id, label: delta < 0 ? `Move ${title} earlier` : `Move ${title} later` });
    }
    return { widgets };
  });
  const addWidget = (widget: StudioDashboardWidgetContribution) => {
    update(value => {
      const existing = value.widgets.find(entry => entry.id === widget.id);
      if (existing) {
        return {
          widgets: value.widgets.map(entry => entry.id === widget.id
            ? { ...entry, visible: true, options: { ...entry.options, keepVisible: true } }
            : entry)
        };
      }
      return {
        widgets: [...value.widgets, { id: widget.id, size: widget.defaultSize, visible: true, options: { keepVisible: true } }]
      };
    });
    setPickerOpen(false);
    setPickerQuery("");
  };
  const reset = () => {
    void store.reset().then(value => {
      setDocument({ ...value, value: reconcileHomeLayout(value.value, available) });
      setEditing(false);
    }).catch(() => setPreferenceError("Home layout could not be reset."));
  };
  const saveDefault = () => {
    void store.saveDefault(document).then(() => setPreferenceError(null)).catch(() => setPreferenceError("The server default could not be saved."));
  };

  const addable = [...hidden.map(entry => known.get(entry.id)!), ...missing]
    .filter((widget, index, items) => items.findIndex(item => item.id === widget.id) === index);
  const filteredAddable = addable.filter(widget => {
    const query = pickerQuery.trim().toLowerCase();
    return !query || widget.title.toLowerCase().includes(query) || widget.id.toLowerCase().includes(query);
  });

  return (
    <section ref={pageRef} className={`studio-page home-page${editing ? " home-page--editing" : ""}`}>
      <StudioPageHeader headingLevel={2} title="Home" description={editing ? "Add, remove and reorder widgets. Changes save as you go." : undefined}
        refresh={available.length || editing ? {
          id: "home",
          label: "Refresh Home",
          onRefresh: () => setRefreshVersion(value => value + 1),
          refreshing: loadingWidgets > 0,
          autoRefresh: true,
          intervalMs: refreshIntervalMs,
          onIntervalChange: setRefreshIntervalMs,
          intervals: homeRefreshIntervals
        } : undefined}
        actions={editing ? (
            <>
              <StudioButton type="button" onClick={() => { setPickerOpen(true); setPickerQuery(""); }}><Plus size={15} /> Add widget</StudioButton>
              <StudioButton type="button" onClick={reset}>Reset to default</StudioButton>
              {canSaveDefault && !store.anonymous ? <StudioButton type="button" onClick={saveDefault}>Save as server default</StudioButton> : null}
              <StudioButton type="button" onClick={() => { setEditing(false); closePicker(); }}>Done</StudioButton>
            </>
          ) : (
            <>
              {available.length ? <StudioButton ref={editButtonRef} type="button" onClick={() => setEditing(true)}>Edit home</StudioButton> : null}
              {homeActions.map(action => (
                <NavigationLink key={action.id} className="studio-button" data-variant="primary" path={action.path} onNavigate={navigate}>
                  <Plus size={15} aria-hidden="true" /> {action.label}
                </NavigationLink>
              ))}
            </>
          )} />
      <div className="visually-hidden" aria-live="polite">{liveMessage}</div>
      {preferenceError ? <div role="status">{preferenceError}</div> : null}
      <div className="dashboard-grid">
        {visible.length ? visible.map(entry => {
          const widget = known.get(entry.id)!;
          return (
            <WidgetFrame
              key={entry.id}
              api={api}
              navigate={navigate}
              widget={widget}
              size={entry.size}
              settings={widgetSettings.get(entry.id)}
              refreshIntervalMs={refreshIntervalMs}
              globalRefreshVersion={refreshVersion}
              trackLoading={trackWidgetLoading}
              active={active}
              cacheScopeKey={cacheScopeKey}
              pinned={pinnedWidgetIds.includes(entry.id)}
              editing={editing}
              onMove={delta => move(entry.id, delta)}
              onHide={() => patchEntry(entry.id, { visible: false, options: { ...entry.options, dismissed: true } })}
              onSize={size => patchEntry(entry.id, { size })}
              onSettings={settings => patchEntry(entry.id, { options: settings as Record<string, unknown> })}
              onSnapshot={widget.isComplete
                ? snapshot => { markFailed(widget.id, false); if (widget.isComplete?.(snapshot)) markComplete(widget.id); }
                : undefined}
              onFailed={widget.isComplete ? () => markFailed(widget.id, true) : undefined}
            />
          );
        }) : available.length ? (
          <div className="dashboard-empty">
            <House size={22} />
            <span>No Home widgets are visible.</span>
            <StudioButton type="button" onClick={() => { setEditing(true); setPickerOpen(true); }}>Add widget</StudioButton>
          </div>
        ) : (
          <HomeUnavailable contributedCount={contributedCount} discoveryError={api.backendSession?.capabilities ? undefined : api.backendSession?.discoveryError} />
        )}
        {editing ? (
          <StudioButton type="button" className="home-add-slot" onClick={() => { setPickerOpen(true); setPickerQuery(""); }}>
            ＋ Add widget
          </StudioButton>
        ) : null}
      </div>
      {pickerOpen ? (
        <StudioDialog open title="Add widget" onClose={closePicker} dismissOnOutsideClick={false} initialFocusRef={pickerSearchRef}>
            <StudioSearchInput ref={pickerSearchRef} aria-label="Search widgets" placeholder="Search widgets" value={pickerQuery} onChange={event => setPickerQuery(event.target.value)} />
            <AddWidgetGroup title="Core" widgets={filteredAddable.filter(widget => widget.core)} hidden={hidden} onAdd={addWidget} />
            <AddWidgetGroup title="From modules" widgets={filteredAddable.filter(widget => !widget.core)} hidden={hidden} onAdd={addWidget} />
            {!filteredAddable.length ? <p>No widgets match.</p> : null}
        </StudioDialog>
      ) : null}
    </section>
  );
}

/** Home with nothing to show: no module contributes a widget, or the installed widgets are all unavailable here. */
function HomeUnavailable({ contributedCount, discoveryError }: { contributedCount: number; discoveryError?: string }) {
  const message = contributedCount === 0
    ? "No installed module adds content to Home yet. Install or enable a module that contributes Home widgets, such as the workflow dashboard."
    : discoveryError
      ? "Home content is unavailable because the backend's capabilities could not be discovered."
      : "The installed Home widgets need a backend capability, a module feature or a permission that this session lacks.";
  return (
    <div className="dashboard-empty" role="status">
      <House size={22} />
      <span>{message}</span>
      {contributedCount > 0 && discoveryError ? <span className="home-unavailable-reason">{discoveryError}</span> : null}
    </div>
  );
}

function AddWidgetGroup({
  title,
  widgets,
  hidden,
  onAdd
}: {
  title: string;
  widgets: StudioDashboardWidgetContribution[];
  hidden: HomeWidgetLayoutEntry[];
  onAdd(widget: StudioDashboardWidgetContribution): void;
}) {
  if (!widgets.length) return null;
  return (
    <section>
      <h5>{title}</h5>
      <ul className="home-add-widget-list">
        {widgets.map(widget => {
          const hiddenEntry = hidden.find(entry => entry.id === widget.id);
          const reason = hiddenEntry?.options?.autoHidden
            ? "Hidden: all steps done"
            : hiddenEntry?.options?.dismissed
              ? "Dismissed"
              : hiddenEntry
                ? "Hidden"
                : undefined;
          return (
            <li key={widget.id}>
              <StudioButton type="button" aria-describedby={widget.description ? `${widget.id}-description` : undefined} onClick={() => onAdd(widget)}>
                {widget.title}
                {reason ? <span> {reason}</span> : null}
              </StudioButton>
              {widget.description ? <span id={`${widget.id}-description`}>{widget.description}</span> : null}
            </li>
          );
        })}
      </ul>
    </section>
  );
}

function resolveWidgetSettings(defaults: unknown, options?: Record<string, unknown>): unknown {
  if (!isSettingsRecord(defaults)) return options ?? defaults;
  return { ...defaults, ...(options ?? {}) };
}

function isSettingsRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}
