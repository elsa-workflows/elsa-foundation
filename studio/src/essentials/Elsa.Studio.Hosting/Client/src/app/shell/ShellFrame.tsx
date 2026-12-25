import { StudioIconButton, StudioShellBreadcrumbTarget } from "@elsa-workflows/studio-ui";
import React, { useEffect, useId, useState } from "react";
import { CircleHelp, ExternalLink, Github, PanelLeftClose, PanelLeftOpen, Shield } from "lucide-react";
import type { StudioNavigationContribution, StudioPanelContribution } from "../../sdk";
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
  navigation, panels, path, title, backendAction, tabsAction, assistantAction, notificationAction, accountAction,
  enabledFeatures, onNavigate, tabStrip, contentRef, toastHost, children
}: ShellFrameProps) {
  const [collapsed, setCollapsed] = useState(() => window.localStorage.getItem(pageListCollapsedStorageKey) === "true");
  const [breadcrumbTarget, setBreadcrumbTarget] = useState<HTMLDivElement | null>(null);
  const contentId = useId();
  const phone = useMediaQuery(phoneQuery);
  const compact = useMediaQuery(compactQuery);
  const accessible = filterAccessibleNavigation(navigation, useShellNavigationAccess(enabledFeatures));
  const areas = getNavigationAreas(accessible);
  const { areaId, itemId } = findNavigationLocation(path, navigation, accessible);
  const area = areas.find(candidate => candidate.id === areaId);
  const branding = getStudioBranding();
  const links = getBrandingLinks(branding);

  useEffect(() => {
    window.localStorage.setItem(pageListCollapsedStorageKey, String(collapsed));
  }, [collapsed]);

  const topbar = (
    <header ref={publishHeaderBottom} className="topbar">
      {!compact && area && hasPageList(area) ? (
        <StudioIconButton type="button" aria-label={collapsed ? "Show page list" : "Hide page list"} title={collapsed ? "Show page list" : "Hide page list"}
          aria-expanded={!collapsed} onClick={() => setCollapsed(current => !current)}>
          {collapsed ? <PanelLeftOpen size={16} /> : <PanelLeftClose size={16} />}
        </StudioIconButton>
      ) : null}
      <div className="topbar-location">
        {/* A page that is its whole area, such as Home, already has the area's name as its title. */}
        <span className="topbar-area">{area && area.label !== title ? area.label : branding.productName}</span>
        <div ref={setBreadcrumbTarget} className="topbar-breadcrumbs" />
      </div>
      <div className="topbar-actions">
        <PageSearch areas={areas} links={links} onNavigate={onNavigate} />
        {tabsAction}
        {backendAction}
        {assistantAction}
        {notificationAction}
        {/* A phone has no room for these; search lists them on every screen size. */}
        {phone ? null : links.map(({ href, label, icon: Icon }) => <a key={label} href={href} aria-label={label} title={label}><Icon size={18} /></a>)}
        {phone ? accountAction : null}
      </div>
    </header>
  );

  return (
    <div className="studio-shell">
      <a className="shell-skip-link" href={`#${contentId}`} onClick={skipToContent}>Skip to content</a>
      <ShellNavigation areas={areas} currentAreaId={areaId} currentItemId={itemId} docked={!compact && !collapsed}
        account={phone ? undefined : accountAction} onNavigate={onNavigate} />
      <div className="main-frame">
        {/* The page shows its own title. This one names the page for assistive technology, also while it loads. */}
        <h1 className="shell-title">{title}</h1>
        {phone ? null : topbar}
        {tabStrip}
        <main id={contentId} className="content" ref={contentRef}>
          {/* On a phone the top bar scrolls away with the page, which leaves the area bar as the only fixed bar. */}
          {phone ? topbar : null}
          <StudioShellBreadcrumbTarget.Provider value={breadcrumbTarget}>{children}</StudioShellBreadcrumbTarget.Provider>
        </main>
      </div>
      {panels.length > 0 ? <BottomPanel panels={panels} /> : null}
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

/** The content takes focus only for this jump, so that clicking a page's background keeps leaving focus alone. */
function skipToContent(event: React.MouseEvent<HTMLAnchorElement>) {
  event.preventDefault();
  const content = document.getElementById(event.currentTarget.hash.slice(1))!;
  content.tabIndex = -1;
  content.focus();
  content.addEventListener("blur", () => content.removeAttribute("tabindex"), { once: true });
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
