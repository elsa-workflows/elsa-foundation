import { StudioIconButton, StudioTabPanel, StudioTabs, tabElementIds } from "@elsa-workflows/studio-ui";
import React, { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { ChevronDown, ChevronUp, Maximize2, Minimize2 } from "lucide-react";
import type { StudioPanelContribution } from "@elsa-workflows/studio-sdk";

const bottomPanelHeightStorageKey = "elsa-studio-bottom-panel-height";
const activeBottomPanelStorageKey = "elsa-studio-active-bottom-panel";
const bottomPanelCollapsedStorageKey = "elsa-studio-bottom-panel-collapsed";
const bottomPanelMaximizedStorageKey = "elsa-studio-bottom-panel-maximized";
const defaultBottomPanelHeight = 260;
const minBottomPanelHeight = 140;
const maxBottomPanelHeight = 560;
const minWorkspaceHeight = 280;

/** Keep bottom-anchored overlays above the dock, including floating layouts and dock resizing. */
function useShellBottomInset(panelRef: React.RefObject<HTMLElement | null>) {
  const [panelHeight, setPanelHeight] = useState<number>();
  useLayoutEffect(() => {
    const panel = panelRef.current;
    if (!panel) return;
    const root = document.documentElement;
    const publish = () => {
      const bounds = panel.getBoundingClientRect();
      root.style.setProperty("--studio-shell-bottom-inset", `${Math.max(0, Math.round(window.innerHeight - bounds.top))}px`);
      if (bounds.height > 0) setPanelHeight(Math.round(bounds.height));
    };
    publish();
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(publish);
    observer?.observe(panel);
    if (panel.parentElement) observer?.observe(panel.parentElement);
    window.addEventListener("resize", publish);
    return () => {
      observer?.disconnect();
      window.removeEventListener("resize", publish);
      root.style.removeProperty("--studio-shell-bottom-inset");
    };
  }, [panelRef]);
  return panelHeight;
}

export function BottomPanel({ panels }: { panels: StudioPanelContribution[] }) {
  const panelRef = useRef<HTMLElement>(null);
  const panelHeight = useShellBottomInset(panelRef);
  const initialMaximized = getInitialBoolean(bottomPanelMaximizedStorageKey, false);
  const [height, setHeight] = useState(getInitialBottomPanelHeight);
  const [activePanelId, setActivePanelId] = useState(getInitialActiveBottomPanelId);
  const [collapsed, setCollapsed] = useState(() => !initialMaximized && getInitialBoolean(bottomPanelCollapsedStorageKey, true));
  const [maximized, setMaximized] = useState(() => initialMaximized);
  const activePanel = panels.find(panel => panel.id === activePanelId) ?? panels[0];
  // `activePanel` is `panels.find(...) ?? panels[0]`, so it is always a member of `panels`.
  const activePanelIndex = panels.indexOf(activePanel);
  const ActivePanelComponent = activePanel.component;
  const tabsBaseId = useId();

  useEffect(() => {
    if (activePanelId && !panels.some(panel => panel.id === activePanelId)) {
      setActivePanelId("");
    }
  }, [activePanelId, panels]);

  useEffect(() => {
    if (height === null) window.localStorage.removeItem(bottomPanelHeightStorageKey);
    else window.localStorage.setItem(bottomPanelHeightStorageKey, String(height));
  }, [height]);

  useEffect(() => {
    if (activePanelId && activePanel?.id) {
      window.localStorage.setItem(activeBottomPanelStorageKey, activePanel.id);
    } else window.localStorage.removeItem(activeBottomPanelStorageKey);
  }, [activePanelId, activePanel?.id]);

  useEffect(() => {
    if (collapsed) window.localStorage.removeItem(bottomPanelCollapsedStorageKey);
    else window.localStorage.setItem(bottomPanelCollapsedStorageKey, "false");
  }, [collapsed]);

  useEffect(() => {
    if (maximized) window.localStorage.setItem(bottomPanelMaximizedStorageKey, "true");
    else window.localStorage.removeItem(bottomPanelMaximizedStorageKey);
  }, [maximized]);

  useEffect(() => {
    document.body.classList.toggle("bottom-panel-maximized", maximized);
    return () => document.body.classList.remove("bottom-panel-maximized");
  }, [maximized]);

  useEffect(() => {
    if (!maximized) {
      return;
    }

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        setMaximized(false);
      }
    };

    window.addEventListener("keydown", handleKeyDown);
    return () => window.removeEventListener("keydown", handleKeyDown);
  }, [maximized]);

  useEffect(() => {
    if (maximized) {
      return;
    }

    const handleResize = () => setHeight(current => current === null ? null : clampBottomPanelHeight(current));
    window.addEventListener("resize", handleResize);
    return () => window.removeEventListener("resize", handleResize);
  }, [maximized]);

  function startResize(event: React.PointerEvent<HTMLDivElement>) {
    event.preventDefault();
    setCollapsed(false);
    setMaximized(false);

    const startY = event.clientY;
    const startHeight = panelHeight ?? height ?? defaultBottomPanelHeight;

    document.body.classList.add("bottom-panel-resizing");

    const handlePointerMove = (moveEvent: PointerEvent) => {
      setHeight(clampBottomPanelHeight(startHeight + startY - moveEvent.clientY));
    };

    const stopResize = () => {
      document.body.classList.remove("bottom-panel-resizing");
      window.removeEventListener("pointermove", handlePointerMove);
      window.removeEventListener("pointerup", stopResize);
      window.removeEventListener("pointercancel", stopResize);
    };

    window.addEventListener("pointermove", handlePointerMove);
    window.addEventListener("pointerup", stopResize);
    window.addEventListener("pointercancel", stopResize);
  }

  function handleResizeKeyDown(event: React.KeyboardEvent<HTMLDivElement>) {
    const currentHeight = panelHeight ?? height ?? defaultBottomPanelHeight;
    if (event.key === "ArrowUp") {
      event.preventDefault();
      setCollapsed(false);
      setHeight(current => clampBottomPanelHeight((current ?? currentHeight) + 16));
    } else if (event.key === "ArrowDown") {
      event.preventDefault();
      setHeight(current => clampBottomPanelHeight((current ?? currentHeight) - 16));
    } else if (event.key === "Home") {
      event.preventDefault();
      setHeight(minBottomPanelHeight);
    } else if (event.key === "End") {
      event.preventDefault();
      setHeight(clampBottomPanelHeight(maxBottomPanelHeight));
    }
  }

  function toggleCollapsed() {
    setCollapsed(current => {
      const next = !current;
      if (next) {
        setMaximized(false);
      }
      return next;
    });
  }

  function toggleMaximized() {
    setMaximized(current => {
      const next = !current;
      if (next) {
        setCollapsed(false);
      }
      return next;
    });
  }

  return (
    <section
      ref={panelRef}
      className={`bottom-panel ${collapsed ? "collapsed" : ""} ${maximized ? "maximized" : ""}`}
      style={height === null ? undefined : { "--bottom-panel-height": `${height}px` } as React.CSSProperties}
      aria-label="Bottom panel"
    >
      {!collapsed && !maximized ? (
        <div
          className="bottom-panel-resize-handle"
          role="separator"
          aria-label="Resize bottom panel"
          aria-orientation="horizontal"
          aria-valuemin={minBottomPanelHeight}
          aria-valuemax={getMaxBottomPanelHeight()}
          aria-valuenow={panelHeight ?? height ?? defaultBottomPanelHeight}
          tabIndex={0}
          onPointerDown={startResize}
          onKeyDown={handleResizeKeyDown}
        />
      ) : null}
      <div className="bottom-panel-tabs">
        <StudioTabs
          className="bottom-panel-tab-list"
          ariaLabel="Bottom panels"
          baseId={tabsBaseId}
          compact
          tabs={panels.map(panel => ({ id: panel.id, label: panel.title }))}
          activeTab={activePanel.id}
          onSelect={id => {
            setActivePanelId(id);
            setCollapsed(false);
          }}
        />
        <div className="bottom-panel-actions" aria-label="Bottom panel controls">
          <StudioIconButton
            type="button"
            className="bottom-panel-action-button"
            aria-label={collapsed ? "Expand bottom panel" : "Collapse bottom panel"}
            title={collapsed ? "Expand" : "Collapse"}
            onClick={toggleCollapsed}
          >
            {collapsed ? <ChevronUp size={15} /> : <ChevronDown size={15} />}
          </StudioIconButton>
          <StudioIconButton
            type="button"
            className="bottom-panel-action-button"
            aria-label={maximized ? "Restore bottom panel" : "Maximize bottom panel"}
            title={maximized ? "Restore" : "Maximize"}
            onClick={toggleMaximized}
          >
            {maximized ? <Minimize2 size={15} /> : <Maximize2 size={15} />}
          </StudioIconButton>
        </div>
      </div>
      {panels.map((panel, index) => panel.id === activePanel.id ? null : (
        <StudioTabPanel key={panel.id} baseId={tabsBaseId} index={index} hidden>{null}</StudioTabPanel>
      ))}
      <div
        className="bottom-panel-content"
        role="tabpanel"
        id={tabElementIds(tabsBaseId, activePanelIndex).panelId}
        aria-labelledby={tabElementIds(tabsBaseId, activePanelIndex).tabId}
        // When collapsed the content is visually hidden; `inert` also removes it from the tab order and
        // the accessibility tree so keyboard/AT users don't land on off-screen controls (React 19).
        inert={collapsed}
      >
        <ActivePanelComponent />
      </div>
    </section>
  );
}

function getMaxBottomPanelHeight() {
  if (typeof window === "undefined") {
    return maxBottomPanelHeight;
  }

  return Math.max(minBottomPanelHeight, Math.min(maxBottomPanelHeight, window.innerHeight - minWorkspaceHeight));
}

function clampBottomPanelHeight(value: unknown) {
  const number = Number(value);
  if (!Number.isFinite(number)) {
    return defaultBottomPanelHeight;
  }

  return Math.min(getMaxBottomPanelHeight(), Math.max(minBottomPanelHeight, Math.round(number)));
}

function getInitialBottomPanelHeight() {
  if (typeof window === "undefined") return null;
  const savedHeight = window.localStorage.getItem(bottomPanelHeightStorageKey);
  return savedHeight === null ? null : clampBottomPanelHeight(savedHeight);
}

function getInitialActiveBottomPanelId() {
  if (typeof window === "undefined") {
    return "";
  }

  return window.localStorage.getItem(activeBottomPanelStorageKey) ?? "";
}

function getInitialBoolean(storageKey: string, fallback: boolean) {
  if (typeof window === "undefined") {
    return fallback;
  }

  const value = window.localStorage.getItem(storageKey);
  return value === null ? fallback : value === "true";
}
