import { Activity, PackagePlus, PackageSearch, Paintbrush } from "lucide-react";
import type { StudioNavigationContribution } from "@elsa-workflows/studio-sdk";
import { compareNavigationItems, filterAccessibleNavigation, type NavigationAccess } from "./placement";

const hostNavigation: StudioNavigationContribution[] = [
  { id: "appearance", label: "Appearance", path: "/settings/appearance", activePathPrefix: "/settings/appearance", order: 10, icon: Paintbrush, placement: "settings" },
  { id: "modules", label: "Modules", path: "/modules", activePathPrefix: "/modules", order: 10, icon: PackageSearch, placement: "admin" },
  { id: "package-feeds", label: "Package feeds", path: "/package-feeds", activePathPrefix: "/package-feeds", order: 30, icon: PackagePlus, placement: "admin" },
  { id: "diagnostics", label: "Diagnostics", path: "/diagnostics", activePathPrefix: "/diagnostics", order: 60, icon: Activity, placement: "operate", childDisplay: "views", viewLabel: "Overview" }
];

/** The host's own entries plus the modules'. Diagnostics appears only when it has something to show. */
export function getStudioNavigation(
  moduleNavigation: StudioNavigationContribution[],
  options: { hasDiagnosticWidgets?: boolean; access?: NavigationAccess } = {}
) {
  const navigation = [...hostNavigation, ...moduleNavigation]
    .filter((item, index, items) => items.findIndex(candidate => candidate.id === item.id) === index)
    .sort(compareNavigationItems);
  if (options.hasDiagnosticWidgets || getDiagnosticDestinations(filterAccessibleNavigation(navigation, options.access)).length > 0) {
    return navigation;
  }
  return navigation.filter(item => item.id !== "diagnostics");
}

export function getDiagnosticDestinations(navigation: StudioNavigationContribution[]) {
  const navigationById = new Map(navigation.map(item => [item.id, item]));
  const diagnosticsRegistered = navigationById.has("diagnostics");

  function isDiagnosticsDescendant(item: StudioNavigationContribution) {
    if (!diagnosticsRegistered) return false;

    const visited = new Set([item.id]);
    let parentId = item.parentId;
    while (parentId) {
      if (parentId === "diagnostics") return true;
      if (visited.has(parentId)) return false;
      visited.add(parentId);
      parentId = navigationById.get(parentId)?.parentId;
    }
    return false;
  }

  return navigation.filter(item => {
    if (item.id === "diagnostics" || item.path === "/diagnostics") return false;
    return isDiagnosticsDescendant(item);
  });
}
