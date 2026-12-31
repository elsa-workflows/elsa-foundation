import React, { useCallback, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import type { StudioNavigationContribution } from "@elsa-workflows/studio-sdk";
import { StudioPageViewsOutletContext } from "@elsa-workflows/studio-ui";
import { compareNavigationItems, getChildNavigationItems } from "./placement";
import { isNavigationItemActive } from "./active";
import { NavigationLink } from "./NavigationLink";
import "./navigation.css";

export const diagnosticsModuleLoadStatusView: StudioNavigationContribution = {
  id: "module-load-status",
  label: "Module load status",
  description: "See which modules Studio loaded, and why one is missing.",
  path: "/diagnostics/modules",
  parentId: "diagnostics",
  order: 999
};

export function findNavigationViews(path: string, navigation: StudioNavigationContribution[]) {
  return navigation.flatMap(parent => {
    if (parent.childDisplay !== "views") return [];
    const children = getChildNavigationItems(navigation, parent).sort(compareNavigationItems);
    const extra = parent.id === "diagnostics" && !children.some(child => child.path === diagnosticsModuleLoadStatusView.path)
      ? [diagnosticsModuleLoadStatusView]
      : [];
    const views = [...(parent.viewLabel ? [{ ...parent, label: parent.viewLabel }] : []), ...children, ...extra];
    return views.some(view => view.path === path) ? [{ parent, views }] : [];
  })[0];
}

/** These are routed views, so links keep bookmarks and native new-tab intent. */
export function NavigationViews({ parent, views, path, onNavigate, ...props }: Pick<React.ComponentPropsWithRef<"nav">, "ref" | "onFocus" | "onBlur"> & {
  parent: StudioNavigationContribution;
  views: StudioNavigationContribution[];
  path: string;
  onNavigate(path: string): void;
}) {
  return <nav {...props} className="studio-view-navigation" aria-label={`${parent.label} views`}>
    {views.map(view => <NavigationLink key={view.id} path={view.path} current={isNavigationItemActive(view, path, views)} onNavigate={onNavigate}>{view.label}</NavigationLink>)}
  </nav>;
}

/**
 * Places link-based routed views directly beneath the active page's primary `StudioPageHeader`
 * when one registers a views outlet, falling back to the top of the screen if a route renders
 * without a `StudioPageHeader`.
 */
export function NavigationViewsHost({ viewNavigation, path, onNavigate, children }: {
  viewNavigation?: { parent: StudioNavigationContribution; views: StudioNavigationContribution[] };
  path: string;
  onNavigate(path: string): void;
  children: React.ReactNode;
}) {
  const outletsRef = useRef<HTMLElement[]>([]);
  const [outlet, setOutlet] = useState<HTMLElement | null>(null);
  const registerOutlet = useCallback((element: HTMLElement) => {
    outletsRef.current = [...outletsRef.current, element];
    setOutlet(outletsRef.current[0] ?? null);
    return () => {
      outletsRef.current = outletsRef.current.filter(item => item !== element);
      setOutlet(outletsRef.current[0] ?? null);
    };
  }, []);

  // The links move to the header of the next page. React reports no blur for the link that this removes.
  const navRef = useRef<HTMLElement>(null);
  const holdsFocus = useRef(false);
  useLayoutEffect(() => {
    if (!viewNavigation) holdsFocus.current = false;
    else if (holdsFocus.current && document.activeElement === document.body)
      navRef.current?.querySelector<HTMLElement>('[aria-current="page"]')?.focus({ preventScroll: true });
  }, [path, outlet, viewNavigation]);

  const nav = viewNavigation
    ? <NavigationViews {...viewNavigation} path={path} onNavigate={onNavigate} ref={navRef}
        onFocus={() => { holdsFocus.current = true; }} onBlur={() => { holdsFocus.current = false; }} />
    : null;

  return (
    <StudioPageViewsOutletContext.Provider value={viewNavigation ? registerOutlet : null}>
      {nav && !outlet ? nav : null}
      {children}
      {nav && outlet ? createPortal(nav, outlet) : null}
    </StudioPageViewsOutletContext.Provider>
  );
}
