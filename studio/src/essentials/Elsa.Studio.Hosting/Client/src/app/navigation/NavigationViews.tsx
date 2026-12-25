import React from "react";
import type { StudioNavigationContribution } from "@elsa-workflows/studio-sdk";
import { compareNavigationItems, getChildNavigationItems } from "./placement";
import { isNavigationItemActive } from "./active";
import { NavigationLink } from "./NavigationLink";
import "./navigation.css";

export function findNavigationViews(path: string, navigation: StudioNavigationContribution[]) {
  return navigation.flatMap(parent => {
    if (parent.childDisplay !== "views") return [];
    const children = getChildNavigationItems(navigation, parent).sort(compareNavigationItems);
    const views = [...(parent.viewLabel ? [{ ...parent, label: parent.viewLabel }] : []), ...children];
    return views.some(view => view.path === path) ? [{ parent, views }] : [];
  })[0];
}

/** These are routed views, so links keep bookmarks and native new-tab intent. */
export function NavigationViews({ parent, views, path, onNavigate }: {
  parent: StudioNavigationContribution;
  views: StudioNavigationContribution[];
  path: string;
  onNavigate(path: string): void;
}) {
  return <nav className="studio-view-navigation" aria-label={`${parent.label} views`}>
    {views.map(view => <NavigationLink key={view.id} path={view.path} current={isNavigationItemActive(view, path, views)} onNavigate={onNavigate}>{view.label}</NavigationLink>)}
  </nav>;
}
