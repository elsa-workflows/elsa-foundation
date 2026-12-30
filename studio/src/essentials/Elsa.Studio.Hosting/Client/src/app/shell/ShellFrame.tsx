import { StudioEditorSurfaceContext, StudioIconButton } from "@elsa-workflows/studio-ui";
import React, { useCallback, useEffect, useId, useRef, useState } from "react";
import { CircleHelp, ExternalLink, Github, PanelLeftClose, PanelLeftOpen, Shield } from "lucide-react";
import type { StudioNavigationContribution, StudioPanelContribution } from "@elsa-workflows/studio-sdk";
import { AppearanceMenu } from "../components/AppearanceMenu";
import { findNavigationLocation, getNavigationAreas, hasPageList } from "../navigation/areas";
import { filterAccessibleNavigation } from "../navigation/placement";
import { useShellNavigationAccess } from "../navigation/useShellNavigationAccess";
import { getStudioBranding } from "../runtime";
import { useMediaQuery } from "../useMediaQuery";
import { BottomPanel } from "./BottomPanel";
import { PageSearch } from "./PageSearch";
import { ShellNavigation } from "./ShellNavigation";
import "./shell.css";

export const pageListCollapsedStorageKey = "elsa-studio.ui.nav.pages-collapsed";
/** These widths are also in shell.css. */
export const phoneQuery = "(max-width: 640px)";
const compactQuery = "(max-width: 1024px)";

export interface ShellFrameProps {
  navigation: StudioNavigationContribution[];
  panels: StudioPanelContribution[];
  path: string;
  title: string;
  backendAction?: React.ReactNode;
  tabsAction?: React.ReactNode;
  assistantAction?: React.ReactNode;
  /** Stands beside the page, or above it where both don't fit. */
  assistant?: React.ReactNode;
  notificationAction?: React.ReactNode;
  accountAction?: React.ReactNode;
  enabledFeatures?: ReadonlySet<string> | readonly string[];
  onNavigate: (path: string) => void;
  /** Shown between the top bar and the content once Studio is ready. */
  tabStrip?: React.ReactNode;
  contentRef?: React.Ref<HTMLElement>;
  /** Fixed host feedback remains available when the dock hides the workspace. */
  toastHost?: React.ReactNode;
  children: React.ReactNode;
}

export function ShellFrame({
  navigation, panels, path, title, backendAction, tabsAction, assistantAction, assistant, notificationAction, accountAction,
  enabledFeatures, onNavigate, tabStrip, contentRef, toastHost, children
}: ShellFrameProps) {
  const [collapsed, setCollapsed] = useState(() => window.localStorage.getItem(pageListCollapsedStorageKey) === "true");
  const [editorSurfaceCount, setEditorSurfaceCount] = useState(0);
  const [editorNavOverride, setEditorNavOverride] = useState<boolean | null>(null);
  const contentId = useId();
  const contentStartRef = useRef<HTMLSpanElement>(null);
  const phone = useMediaQuery(phoneQuery);
  const compact = useMediaQuery(compactQuery);
  const accessible = filterAccessibleNavigation(navigation, useShellNavigationAccess(enabledFeatures));
  const areas = getNavigationAreas(accessible);
  const { areaId, itemId } = findNavigationLocation(path, navigation, accessible);
  const area = areas.find(candidate => candidate.id === areaId);
  const branding = getStudioBranding();
  const links = getBrandingLinks(branding);

  const registerEditorSurface = useCallback(() => {
    setEditorSurfaceCount(count => count + 1);
    return () => {
      setEditorSurfaceCount(count => Math.max(0, count - 1));
    };
  }, []);

  useEffect(() => {
    window.localStorage.setItem(pageListCollapsedStorageKey, String(collapsed));
  }, [collapsed]);

  useEffect(() => {
    setEditorNavOverride(null);
  }, [path]);

  useEffect(() => {
    if (editorSurfaceCount === 0) setEditorNavOverride(null);
  }, [editorSurfaceCount]);

  const inEditor = editorSurfaceCount > 0;
  const effectiveCollapsed = inEditor ? (editorNavOverride ?? true) : collapsed;
  const togglePageList = () => {
    if (inEditor) {
      setEditorNavOverride(current => !(current ?? true));
      return;
    }
    setCollapsed(current => !current);
  };

  const topbar = (
    <header ref={publishHeaderBottom} className="topbar">
      {!compact && area && hasPageList(area) ? (
        <StudioIconButton type="button" variant="ghost" aria-label={effectiveCollapsed ? "Show page list" : "Hide page list"} title={effectiveCollapsed ? "Show page list" : "Hide page list"}
          aria-expanded={!effectiveCollapsed} onClick={togglePageList}>
          {effectiveCollapsed ? <PanelLeftOpen size={16} /> : <PanelLeftClose size={16} />}
        </StudioIconButton>
      ) : null}
      <div className="topbar-location">
        {/* A page that is its whole area, such as Home, already has the area's name as its title. */}
        <span className="topbar-area">{area && area.label !== title ? area.label : branding.productName}</span>
      </div>
      <div className="topbar-actions">
        <PageSearch areas={areas} links={links} onNavigate={onNavigate} />
        {tabsAction}
        {backendAction}
        {assistantAction}
        {notificationAction}
        <AppearanceMenu />
        {/* A phone has no room for these; search lists them on every screen size. */}
        {phone ? null : links.map(({ href, label, icon: Icon }) => <a key={label} href={href} aria-label={label} title={label}><Icon size={18} /></a>)}
        {phone ? accountAction : null}
      </div>
    </header>
  );

  return (
    <div className="studio-shell">
      <a className="shell-skip-link" href={`#${contentId}`} onClick={event => {
        event.preventDefault();
        contentStartRef.current?.focus();
      }}>Skip to content</a>
      <ShellNavigation areas={areas} currentAreaId={areaId} currentItemId={itemId} docked={!compact && !effectiveCollapsed}
        account={phone ? undefined : accountAction} onNavigate={onNavigate} />
      <div className="main-frame">
        {/* The page shows its own title. This one names the page for assistive technology, also while it loads. */}
        <h1 className="shell-title">{title}</h1>
        {phone ? null : topbar}
        {tabStrip}
        <main className="content" ref={contentRef}>
          {/* On a phone the top bar scrolls away with the page, which leaves the area bar as the only fixed bar. */}
          {phone ? topbar : null}
          <span ref={contentStartRef} id={contentId} className="shell-content-start" tabIndex={-1} />
          <StudioEditorSurfaceContext.Provider value={registerEditorSurface}>{children}</StudioEditorSurfaceContext.Provider>
        </main>
      </div>
      {panels.length > 0 ? <BottomPanel panels={panels} /> : null}
      {assistant}
      {toastHost}
    </div>
  );
}

function getBrandingLinks(branding: ReturnType<typeof getStudioBranding>) {
  return [
    ...(branding.showHelpLink ? [branding.helpUrl
      ? { label: "Help", href: branding.helpUrl, icon: CircleHelp }
      : { label: "GitHub", href: "https://github.com/elsa-workflows/elsa-foundation", icon: Github }] : []),
    ...(branding.showPrivacyLink ? [branding.privacyUrl
      ? { label: "Privacy", href: branding.privacyUrl, icon: Shield }
      : { label: "Documentation", href: "https://docs.elsaworkflows.io", icon: ExternalLink }] : [])
  ];
}

/**
 * Publishes the top bar's bottom edge as `--studio-shell-header-bottom` on the document root, so toasts and
 * the notification center stay below it, also while it scrolls away on a phone.
 */
function publishHeaderBottom(header: HTMLElement | null) {
  if (!header) return;
  const frame = header.parentElement;
  const root = document.documentElement;
  const publish = () => root.style.setProperty("--studio-shell-header-bottom", `${Math.max(0, Math.round(header.getBoundingClientRect().bottom))}px`);
  publish();
  const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(publish);
  observer?.observe(header);
  if (frame) observer?.observe(frame);
  window.addEventListener("resize", publish);
  frame?.addEventListener("scroll", publish, { passive: true });
  return () => {
    observer?.disconnect();
    window.removeEventListener("resize", publish);
    frame?.removeEventListener("scroll", publish);
    root.style.removeProperty("--studio-shell-header-bottom");
  };
}
