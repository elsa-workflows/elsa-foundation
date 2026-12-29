import { describe, expect, it } from "vitest";
import { findNavigationLocation, getNavigationAreas, hasPageList, listAreaPages } from "../app/navigation/areas";
import { findNavigationViews } from "../app/navigation/NavigationViews";
import { filterAccessibleNavigation, getChildNavigationItems } from "../app/navigation/placement";
import { getStudioNavigation } from "../app/navigation/studioNavigation";
import { getSettingsSectionGroups, isSettingsSurfacePath } from "../app/settings/settingsSections";
import type { StudioNavigationContribution } from "../sdk";

const entries: StudioNavigationContribution[] = [
  { id: "home", label: "Home", path: "/dashboard", placement: "home" },
  { id: "workflows", label: "Workflows", path: "/workflows/definitions", activePathPrefix: "/workflows", placement: "build", childDisplay: "views" },
  { id: "definitions", label: "Definitions", path: "/workflows/definitions", parentId: "workflows", order: 10 },
  { id: "tags", label: "Tags", path: "/workflows/tags", parentId: "workflows", order: 20 },
  { id: "runs", label: "Runs", path: "/workflows/instances", activePathPrefix: "/workflows/instances", parentId: "workflows", placement: "operate", order: 10 },
  { id: "tasks", label: "User tasks", path: "/tasks", placement: "operate", order: 20 },
  { id: "catalog", label: "Catalog", path: "/catalog", placement: "library" },
  { id: "records", label: "Records", path: "/catalog/records", parentId: "catalog" }
];
const areaIds = (navigation: StudioNavigationContribution[]) => getNavigationAreas(navigation).map(area => area.id);
const labels = (navigation: StudioNavigationContribution[], id: string) => {
  const area = getNavigationAreas(navigation).find(candidate => candidate.id === id);
  return area ? listAreaPages(area).map(page => page.item.label) : [];
};

describe("navigation areas", () => {
  it("has five areas in a fixed order, and leaves out an area without pages", () => {
    expect(areaIds(getStudioNavigation(entries))).toEqual(["home", "build", "operate", "library", "settings"]);
    expect(areaIds(getStudioNavigation([]))).toEqual(["settings"]);
  });

  it("lists a child under its own area when it declares one, and beside its parent otherwise", () => {
    const navigation = getStudioNavigation(entries);
    expect(labels(navigation, "build")).toEqual(["Workflows"]);
    expect(labels(navigation, "operate")).toEqual(["Runs", "User tasks"]);
    expect(labels(navigation, "library")).toEqual(["Catalog", "Records"]);
  });

  it("does not place an extension that declares no area", () => {
    const navigation = getStudioNavigation([{ id: "example", label: "Example", path: "/example" }]);
    expect(getNavigationAreas(navigation).flatMap(listAreaPages).map(page => page.item.id)).not.toContain("example");
  });

  it("has a page list only when there is more than one page", () => {
    const areas = getNavigationAreas(getStudioNavigation(entries));
    expect(areas.filter(hasPageList).map(area => area.id)).toEqual(["operate", "library", "settings"]);
  });

  it("groups settings and links them to their Settings address", () => {
    const settings = getNavigationAreas(getStudioNavigation(entries)).find(area => area.id === "settings")!;
    expect(settings.groups.map(group => [group.label, group.pages.map(page => page.path)])).toEqual([
      ["Studio", ["/settings/appearance"]],
      ["Administration", ["/settings/modules", "/settings/package-feeds"]]
    ]);
  });

  it.each([
    ["/dashboard", { areaId: "home", itemId: "home" }],
    ["/workflows/tags/region", { areaId: "build", itemId: "tags" }],
    ["/workflows/instances/42", { areaId: "operate", itemId: "runs" }],
    ["/catalog/records", { areaId: "library", itemId: "records" }],
    ["/settings/appearance", { areaId: "settings", itemId: "appearance" }],
    ["/modules", { areaId: "settings", itemId: "modules" }],
    ["/unknown", {}]
  ])("finds %s in the navigation", (path, location) => {
    const navigation = getStudioNavigation(entries);
    expect(findNavigationLocation(path, navigation, navigation)).toEqual(location);
  });

  it("keeps a settings page the user may not open in Settings, without a current entry", () => {
    const navigation = getStudioNavigation(entries);
    const accessible = filterAccessibleNavigation(navigation, { authenticated: true, canReadAdmin: false });
    expect(findNavigationLocation("/modules", navigation, accessible)).toEqual({ areaId: "settings", itemId: undefined });
  });
});

describe("parents that open their first accessible child", () => {
  it("retains executable links on runtime-only hosts without a dead Definitions link", () => {
    const navigation: StudioNavigationContribution[] = [
      { id: "workflows", label: "Workflows", path: "/definitions", placement: "build", childDisplay: "links" },
      { id: "definitions", label: "Definitions", path: "/definitions", parentId: "workflows", requiresFeature: "design" },
      { id: "executables", label: "Executables", path: "/executables", parentId: "workflows", requiresFeature: "runtime" }
    ];
    const visible = filterAccessibleNavigation(navigation, { enabledFeatures: ["runtime"] });
    expect(visible.find(item => item.id === "workflows")?.path).toBe("/executables");
    expect(getChildNavigationItems(visible, visible.find(item => item.id === "workflows")!).map(item => item.id)).toEqual(["executables"]);
    expect(findNavigationViews("/executables", visible)).toBeUndefined();
  });

  it("omits an empty links parent instead of retaining a dead default route", () => {
    const navigation: StudioNavigationContribution[] = [
      { id: "workflows", label: "Workflows", path: "/definitions", placement: "build", childDisplay: "links" },
      { id: "definitions", label: "Definitions", path: "/definitions", parentId: "workflows", requiresFeature: "design" }
    ];
    expect(filterAccessibleNavigation(navigation, { enabledFeatures: [] })).toEqual([]);
  });
});

it("keeps moved settings deep links and their own permissions without adding the host-control gate", () => {
  const navigation: StudioNavigationContribution[] = [
    { id: "authoring-policy", label: "Activity availability", path: "/workflows/activity-availability", placement: "authoring", requiresPermission: "authoring:manage" },
    { id: "cluster-settings", label: "Cluster settings", path: "/cluster/settings", placement: "runtime" },
    { id: "modules", label: "Modules", path: "/modules", placement: "admin" }
  ];
  expect(isSettingsSurfacePath("/cluster/settings", navigation)).toBe(true);
  expect(getSettingsSectionGroups(navigation, { authenticated: true, canReadAdmin: false, permissions: [] }).map(group => group.id)).toEqual(["runtime"]);
  expect(getSettingsSectionGroups(navigation, { authenticated: true, canReadAdmin: false, permissions: ["authoring:manage"] }).map(group => group.id)).toEqual(["authoring", "runtime"]);
});

it("lists a child of a settings page as a page of its own", () => {
  const navigation: StudioNavigationContribution[] = [
    { id: "security", label: "Security", path: "/security", placement: "admin" },
    { id: "keys", label: "Keys", path: "/security-keys", parentId: "security" }
  ];
  const settings = getNavigationAreas(navigation).find(area => area.id === "settings")!;
  expect(listAreaPages(settings).map(page => page.path)).toEqual(["/settings/keys", "/settings/security"]);
  expect(findNavigationLocation("/security-keys", navigation, navigation)).toEqual({ areaId: "settings", itemId: "keys" });
});
