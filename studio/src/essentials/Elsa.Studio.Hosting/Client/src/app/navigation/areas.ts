import { CirclePlay, GitBranch, House, LayoutGrid, SlidersHorizontal, type LucideIcon } from "lucide-react";
import type { StudioNavigationContribution, StudioNavigationPlacement } from "@elsa-workflows/studio-sdk";
import { getSettingsSectionGroups, isSettingsSurfacePath, resolveSettingsSection } from "../settings/settingsSections";
import { settingsPathFor } from "../settings/settingsPaths";
import { resolveActiveNavigationItem } from "./active";
import { compareNavigationItems, getChildNavigationItems, getTopLevelNavigationItemsByPlacement, resolveNavigationPlacement } from "./placement";

const workspaceAreas = [
  { id: "home", label: "Home", icon: House },
  { id: "build", label: "Build", icon: GitBranch },
  { id: "operate", label: "Operate", icon: CirclePlay },
  { id: "library", label: "Library", icon: LayoutGrid }
] as const;
const settingsArea = { id: "settings", label: "Settings", icon: SlidersHorizontal } as const;

export type NavigationAreaId = typeof workspaceAreas[number]["id"] | typeof settingsArea["id"];

export interface NavigationPage {
  item: StudioNavigationContribution;
  path: string;
  /** Pages listed under this one. */
  children: NavigationPage[];
  /** Pages the screen itself offers as views, so only search lists them. */
  views: NavigationPage[];
}

export interface NavigationArea {
  id: NavigationAreaId;
  label: string;
  icon: LucideIcon;
  groups: { id: string; label?: string; pages: NavigationPage[] }[];
}

/** The areas that have a page in `navigation`, which holds only what the user can open. */
export function getNavigationAreas(navigation: StudioNavigationContribution[]): NavigationArea[] {
  const areas: NavigationArea[] = workspaceAreas.map(area => ({
    ...area,
    groups: [{ id: area.id, pages: getTopLevelNavigationItemsByPlacement(navigation, area.id).map(item => createPage(item, navigation)) }]
  }));
  areas.push({
    ...settingsArea,
    groups: getSettingsSectionGroups(navigation).map(({ id, label, sections }) => ({
      id, label, pages: sections.map(item => ({ item, path: settingsPathFor(item), children: [], views: [] }))
    }))
  });
  return areas.filter(area => area.groups.some(group => group.pages.length > 0));
}

function createPage(item: StudioNavigationContribution, navigation: StudioNavigationContribution[]): NavigationPage {
  const children = getChildNavigationItems(navigation, item).sort(compareNavigationItems).map(child => createPage(child, navigation));
  return item.childDisplay === "views"
    ? { item, path: item.path, children: [], views: children }
    : { item, path: item.path, children, views: [] };
}

export function listAreaPages(area: NavigationArea) {
  return area.groups.flatMap(group => group.pages.flatMap(page => [page, ...page.children]));
}

/** An area with one page is that page: its button opens it, and it has no list to show. */
export function hasPageList(area: NavigationArea) {
  return listAreaPages(area).length > 1;
}

/**
 * Where `path` is in the navigation. `navigation` is unfiltered, so a settings page the user may not open
 * still belongs to Settings; the current entry comes from `accessible`.
 */
export function findNavigationLocation(
  path: string,
  navigation: StudioNavigationContribution[],
  accessible: StudioNavigationContribution[]
): { areaId?: NavigationAreaId; itemId?: string } {
  if (isSettingsSurfacePath(path, navigation)) {
    return { areaId: "settings", itemId: resolveSettingsSection(path, getSettingsSectionGroups(accessible))?.id };
  }
  const item = resolveActiveNavigationItem(path, accessible);
  if (!item) return {};
  return { areaId: areaOf(resolveNavigationPlacement(item, accessible)), itemId: item.id };
}

function areaOf(placement: StudioNavigationPlacement | undefined): NavigationAreaId | undefined {
  return workspaceAreas.find(area => area.id === placement)?.id;
}

export function isCurrentPage(page: NavigationPage, itemId: string | undefined) {
  return page.item.id === itemId || page.views.some(view => view.item.id === itemId);
}
