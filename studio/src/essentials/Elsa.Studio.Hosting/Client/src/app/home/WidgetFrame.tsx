import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import React, { useEffect, useId, useRef, useState } from "react";
import { ChevronLeft, ChevronRight, EyeOff, RefreshCw, Settings } from "lucide-react";
import { SkeletonRows, StudioAlert, StudioButton, OverflowMenu, selectSettingEditor, StudioDialog, StudioDialogFooter, StudioField, StudioTimestamp } from "@elsa-workflows/studio-ui";
import { normalizeHomeWidgetSize, type ElsaStudioModuleApi, type StudioDashboardWidgetContribution, type StudioDashboardWidgetSize } from "@elsa-workflows/studio-sdk";
import { useDashboardWidget } from "./useHomeWidget";

const sizeLabels: Record<StudioDashboardWidgetSize, string> = {
  small: "S",
  medium: "M",
  wide: "Wide",
  full: "L"
};

export function WidgetFrame({ api, widget, size, settings, refreshIntervalMs, globalRefreshVersion, trackLoading, active, cacheScopeKey, pinned, editing, onMove, onHide, onSize, onSettings, onSnapshot }: {
  api: ElsaStudioModuleApi;
  widget: StudioDashboardWidgetContribution;
  size: StudioDashboardWidgetSize;
  settings: unknown;
  refreshIntervalMs: number;
  globalRefreshVersion: number;
  /** Called when loading starts; returns what to call when it ends. */
  trackLoading(): () => void;
  active: boolean;
  cacheScopeKey: string;
  pinned: boolean;
  editing: boolean;
  onMove(delta: -1 | 1): void;
  onHide(): void;
  onSize(size: StudioDashboardWidgetSize): void;
  onSettings(value: unknown): void;
  onSnapshot?(snapshot: unknown): void;
}) {
  useStudioTimeZone();
  const runtime = useDashboardWidget(widget, settings, refreshIntervalMs, api.runtime.dashboard?.widgetTimeoutMs ?? 10_000, cacheScopeKey, active);
  const loading = runtime.state.status === "loading" || runtime.state.status === "refreshing";
  useEffect(() => loading ? trackLoading() : undefined, [loading, trackLoading]);
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [bodyResetVersion, setBodyResetVersion] = useState(0);
  useEffect(() => { if (globalRefreshVersion > 0) void runtime.refresh(); }, [globalRefreshVersion]); // eslint-disable-line react-hooks/exhaustive-deps
  const snapshot = runtime.state.status === "ready" || runtime.state.status === "refreshing" ? runtime.state.snapshot : undefined;
  useEffect(() => { if (snapshot !== undefined) onSnapshot?.(snapshot); }, [onSnapshot, snapshot]);
  const bodyResetKey = React.useMemo(
    () => ({ widget, cacheScopeKey, settings, size, updatedAt: "updatedAt" in runtime.state ? runtime.state.updatedAt : undefined, bodyResetVersion }),
    [bodyResetVersion, cacheScopeKey, runtime.state, settings, size, widget]
  );
  const retryBody = () => {
    setBodyResetVersion(version => version + 1);
    if (widget.load) void runtime.refresh();
  };
  const bodyVisible =
    runtime.state.status === "ready" ||
    runtime.state.status === "refreshing" ||
    (runtime.state.status === "idle" && !widget.load);

  return <article className="dashboard-widget" data-widget-id={widget.id} data-size={size} data-editing={editing ? "true" : undefined} aria-labelledby={`${widget.id}-title`} aria-busy={loading}>
    <header className="dashboard-widget-header">
      <div>
        <h3 id={`${widget.id}-title`}>
          {editing ? <span className="home-widget-handle" aria-hidden="true">⠿</span> : null}
          {widget.title}
          {pinned ? <span className="dashboard-widget-pinned">Pinned</span> : null}
        </h3>
        {widget.description ? <p>{widget.description}</p> : null}
      </div>
      {editing ? (
        <div className="dashboard-widget-actions" aria-label={`${widget.title} controls`}>
          <StudioButton type="button" variant="ghost" size="sm" onClick={() => onMove(-1)} aria-label={`Move ${widget.title} earlier`}><ChevronLeft size={15} /></StudioButton>
          <StudioButton type="button" variant="ghost" size="sm" onClick={() => onMove(1)} aria-label={`Move ${widget.title} later`}><ChevronRight size={15} /></StudioButton>
          <StudioField label={`Size of ${widget.title}`}><select aria-label={`Size of ${widget.title}`} value={size} onChange={event => onSize(normalizeHomeWidgetSize(event.target.value))}>
            {widget.supportedSizes.map(option => <option key={option} value={option}>{sizeLabels[option] ?? option}</option>)}
          </select></StudioField>
          {widget.settings ? <StudioButton type="button" variant="ghost" size="sm" onClick={() => setSettingsOpen(true)} aria-label={`Settings for ${widget.title}`}><Settings size={15} /></StudioButton> : null}
          {widget.load ? <StudioButton type="button" variant="ghost" size="sm" onClick={() => void runtime.refresh()} aria-label={`Refresh ${widget.title}`}><RefreshCw size={15} /></StudioButton> : null}
          {!pinned ? <StudioButton type="button" variant="ghost" size="sm" onClick={onHide} aria-label={widget.isComplete ? `Dismiss ${widget.title}` : `Hide ${widget.title}`}><EyeOff size={15} /></StudioButton> : null}
        </div>
      ) : (
        <OverflowMenu
          triggerVariant="ghost"
          ariaLabel={`${widget.title} actions`}
          items={[
            ...(widget.load ? [{ id: "refresh", label: "Refresh", onSelect: () => { void runtime.refresh(); } }] : []),
            ...(widget.settings ? [{ id: "options", label: "Options…", onSelect: () => setSettingsOpen(true) }] : []),
            ...widget.supportedSizes.map(option => ({
              id: `size-${option}`,
              label: `Size ${sizeLabels[option] ?? option}`,
              onSelect: () => onSize(option)
            })),
            ...(!pinned ? [{ id: "remove", label: widget.isComplete ? "Dismiss" : "Remove", destructive: true, onSelect: onHide }] : [])
          ]}
        />
      )}
    </header>
    <div className="dashboard-widget-body">
      {runtime.state.status === "loading" ? <SkeletonRows rows={3} label={`Loading ${widget.title}`} /> : null}
      {runtime.state.status === "error" || runtime.state.status === "timedOut" ? <StudioAlert tone="danger">{runtime.state.error} <StudioButton onClick={() => void runtime.refresh()}>Retry</StudioButton></StudioAlert> : null}
      {bodyVisible ? (
        <WidgetBodyBoundary title={widget.title} resetKey={bodyResetKey} onRetry={retryBody}>
          <React.Suspense fallback={<SkeletonRows rows={3} label={`Loading ${widget.title}`} />}>
            <DashboardWidgetBody widget={widget} snapshot={snapshot} settings={settings} size={size} />
          </React.Suspense>
        </WidgetBodyBoundary>
      ) : null}
    </div>
    {runtime.state.status === "ready" || runtime.state.status === "refreshing" ? <footer>
      Updated <StudioTimestamp value={new Date(runtime.state.updatedAt).toISOString()} format="relative" />
      {runtime.state.nextRefreshAt ? <> · next <StudioTimestamp value={new Date(runtime.state.nextRefreshAt).toISOString()} format="relative" /></> : null}
      {runtime.state.staleAt ? <> · stale <StudioTimestamp value={new Date(runtime.state.staleAt).toISOString()} format="relative" /></> : null}
    </footer> : null}
    {settingsOpen && widget.settings ? <WidgetSettings api={api} widget={widget} value={settings} onSave={value => { onSettings(value); setSettingsOpen(false); }} onClose={() => setSettingsOpen(false)} /> : null}
  </article>;
}

function DashboardWidgetBody({ widget, snapshot, settings, size }: {
  widget: StudioDashboardWidgetContribution;
  snapshot: unknown;
  settings: unknown;
  size: StudioDashboardWidgetSize;
}) {

  if (widget.isEmpty?.(snapshot, settings)) {
    return (
      <div className="dashboard-widget-empty" role="status">
        <strong>{widget.emptyState?.title ?? "No data available"}</strong>
        {widget.emptyState?.description ? <span>{widget.emptyState.description}</span> : null}
      </div>
    );
  }

  const Body = widget.component;
  return <Body snapshot={snapshot} settings={settings} size={size} />;
}

class WidgetBodyBoundary extends React.Component<{
  children: React.ReactNode;
  title: string;
  resetKey: object;
  onRetry(): void;
}, { failed: boolean }> {
  state = { failed: false };

  static getDerivedStateFromError() {
    return { failed: true };
  }

  componentDidUpdate(previous: Readonly<{ resetKey: object }>) {
    if (this.state.failed && previous.resetKey !== this.props.resetKey) {
      this.setState({ failed: false });
    }
  }

  render() {
    if (this.state.failed) {
      return (
        <StudioAlert tone="danger">
          {this.props.title} could not be rendered. <StudioButton onClick={this.props.onRetry}>Retry</StudioButton>
        </StudioAlert>
      );
    }

    return this.props.children;
  }
}

function WidgetSettings({ api, widget, value, onSave, onClose }: { api: ElsaStudioModuleApi; widget: StudioDashboardWidgetContribution; value: unknown; onSave(value: unknown): void; onClose(): void }) {

  const definition = widget.settings!;
  const [draft, setDraft] = useState<Record<string, unknown>>(() => ({ ...(value as Record<string, unknown>) }));
  const [validationError, setValidationError] = useState<string | null>(null);
  const errorId = useId();
  const firstField = useRef<HTMLElement | null>(null);

  function submit(event: React.FormEvent) {
    event.preventDefault();
    const valid = definition.validate(draft);
    if (valid == null) {
      setValidationError("Review the settings and try again.");
      return;
    }
    onSave(valid);
  }

  return <StudioDialog open title={`${widget.title} settings`} onClose={onClose} dismissOnOutsideClick={false}
    initialFocusRef={firstField} onSubmit={submit} footer={<StudioDialogFooter onCancel={onClose} confirmLabel="Save" />}>
      <div className="dashboard-widget-settings-fields" ref={element => {
        firstField.current = element?.querySelector<HTMLElement>("input:not(:disabled), select:not(:disabled), textarea:not(:disabled), button:not(:disabled)") ?? null;
      }}>
        {definition.descriptors.map(descriptor => {
          const editor = selectSettingEditor(api, descriptor);
          const Editor = editor.component;
          const control = <Editor setting={descriptor} value={draft[descriptor.name]} onChange={next => { setDraft(current => ({ ...current, [descriptor.name]: next })); setValidationError(null); }} />;
          return editor.presentsField ? <div key={descriptor.name}>{control}</div>
            : <label key={descriptor.name}><span>{descriptor.displayName}</span>{control}</label>;
        })}
        {validationError ? <p id={errorId} className="dashboard-widget-settings-error" role="alert">{validationError}</p> : null}
      </div>
  </StudioDialog>;
}
