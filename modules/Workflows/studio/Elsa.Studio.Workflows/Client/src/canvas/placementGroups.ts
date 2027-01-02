import type { ActivityCatalogItem } from "../workflow-model/workflowTypes";
import { getActivityDisplay } from "../workflow-model/workflowAdapter";
import type { ActivityPaletteGroup } from "../editor/editorTypes";
import { accepts, type PlacementDecision } from "./activityPlacement";

export const unavailableGroup = "Unavailable here";
export const configurableGroup = "Depends on configuration";

export function matchesSearch(activity: ActivityCatalogItem, search: string) {
  const term = search.trim().toLocaleLowerCase();
  return !term || [getActivityDisplay(activity), activity.activityTypeKey, activity.category, activity.description]
    .some(field => field?.toLocaleLowerCase().includes(term));
}

export function placementGroups(groups: ActivityPaletteGroup[], decisions: Map<string, PlacementDecision>,
  filter: string, restricted: boolean) {
  const available: ActivityPaletteGroup[] = [];
  const allowed: ActivityCatalogItem[] = [];
  const configurable: ActivityCatalogItem[] = [];
  const unavailable: ActivityCatalogItem[] = [];
  for (const group of groups) {
    const activities: ActivityCatalogItem[] = [];
    for (const item of group.activities) {
      const decision = decisions.get(item.activityVersionId);
      if (filter && !decision?.answers.some(a => a.answer !== "Unknown" && a.answer + ":" + a.key === filter)) continue;
      if (!accepts(decision)) unavailable.push(item);
      else if (decision?.status === "Configurable") configurable.push(item);
      else if (restricted) allowed.push(item);
      else activities.push(item);
    }
    if (activities.length) available.push({ ...group, activities });
  }
  for (const [category, activities] of [["Available", allowed], [configurableGroup, configurable], [unavailableGroup, unavailable]] as const) {
    if (activities.length) available.push({ category, activities: activities.sort((a, b) => getActivityDisplay(a).localeCompare(getActivityDisplay(b))) });
  }
  return available;
}
