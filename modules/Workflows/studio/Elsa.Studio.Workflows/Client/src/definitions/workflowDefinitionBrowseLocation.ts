import type { WorkflowLibraryQuery, WorkflowTagFilter } from "./workflowOrganizationApi";

export type WorkflowFolderSelection = "all" | "unfiled" | { id: string };

/** What the definitions list shows. The address holds it, and a saved view keeps it under a name. */
export interface WorkflowDefinitionBrowseLocation {
  folderSelection: WorkflowFolderSelection;
  listState: "active" | "deleted";
  search: string;
  tagFilters?: WorkflowTagFilter[];
  includeDescendants?: boolean;
  favoritesOnly?: boolean;
  sort?: WorkflowLibraryQuery["sort"];
  viewId?: string;
  columns?: string[];
  publicationState?: string;
}

const optionalColumns = ["tags", "location"];
const shownColumns = (columns: readonly string[] = []) => columns.filter(column => optionalColumns.includes(column));
const operators = ["exists", "missing", "any", "all", "none"];

function isTagFilter(value: Partial<WorkflowTagFilter> | null): value is WorkflowTagFilter {
  return typeof value?.tagId === "string" && operators.includes(value.operator!) &&
    (value.valueIds === undefined || Array.isArray(value.valueIds) && value.valueIds.every(id => typeof id === "string"));
}

function parseTagFilters(value: string | null): WorkflowTagFilter[] {
  try {
    const filters: unknown = JSON.parse(value ?? "[]");
    return Array.isArray(filters) && filters.every(isTagFilter) ? filters : [];
  } catch { return []; }
}

/** Conditions on values apply once a value is chosen; the server refuses them before that. */
export function appliedTagFilters({ tagFilters = [] }: WorkflowDefinitionBrowseLocation) {
  return tagFilters.filter(filter => !comparesTagValues(filter.operator) || filter.valueIds?.length);
}

export function comparesTagValues(operator: WorkflowTagFilter["operator"]) {
  return operator !== "exists" && operator !== "missing";
}

/** Conditions in the form and order in which the server keeps them in a saved view. */
function canonicalTagFilters(location: WorkflowDefinitionBrowseLocation) {
  const order = (filter: WorkflowTagFilter) => JSON.stringify([filter.tagId, filter.operator, filter.valueIds]);
  return appliedTagFilters(location).map(({ tagId, operator, valueIds = [] }) => ({ tagId, operator, valueIds: [...valueIds].sort() }))
    .sort((left, right) => order(left) < order(right) ? -1 : 1);
}

export function workflowBrowseQuery(location: WorkflowDefinitionBrowseLocation): WorkflowLibraryQuery {
  const { folderSelection } = location;
  return {
    searchTerm: location.search.trim(), state: location.listState,
    folderId: typeof folderSelection === "object" ? folderSelection.id : null, unfiled: folderSelection === "unfiled",
    includeDescendants: typeof folderSelection === "object" && location.includeDescendants === true,
    favoritesOnly: location.favoritesOnly ?? false, tagFilters: canonicalTagFilters(location), sort: location.sort ?? "name", publicationState: location.publicationState
  };
}

export function workflowBrowseLocationFromQuery(query: WorkflowLibraryQuery, viewId?: string, columns?: string[]): WorkflowDefinitionBrowseLocation {
  return { folderSelection: query.folderId ? { id: query.folderId } : query.unfiled ? "unfiled" : "all",
    listState: query.state === "deleted" ? "deleted" : "active", search: query.searchTerm ?? "", tagFilters: query.tagFilters,
    includeDescendants: query.includeDescendants, favoritesOnly: query.favoritesOnly, sort: query.sort,
    viewId, columns, publicationState: query.publicationState ?? undefined };
}

/** What is left of a location when the server has no folders, tags, favorites and saved views. */
export function withoutOrganization(location: WorkflowDefinitionBrowseLocation): WorkflowDefinitionBrowseLocation {
  return { ...location, folderSelection: "all", tagFilters: undefined, favoritesOnly: false, viewId: undefined, columns: undefined };
}

/** Two locations with the same key show the same list. */
export function workflowBrowseKey(location: WorkflowDefinitionBrowseLocation) {
  return JSON.stringify([workflowBrowseQuery(location), shownColumns(location.columns).sort()]);
}

export function parseWorkflowDefinitionBrowseLocation(search: string): WorkflowDefinitionBrowseLocation {
  const parameters = new URLSearchParams(search);
  const folderId = parameters.get("folderId");
  const state = parameters.get("state");
  const sort = parameters.get("sort");
  return {
    folderSelection: folderId ? { id: folderId } : parameters.get("unfiled") === "true" ? "unfiled" : "all",
    listState: state === "deleted" ? "deleted" : "active",
    search: parameters.get("search") ?? "",
    tagFilters: parseTagFilters(parameters.get("tagFilters")),
    includeDescendants: parameters.get("includeDescendants") === "true",
    favoritesOnly: parameters.get("favoritesOnly") === "true",
    sort: sort === "name-desc" || sort === "modified" ? sort : "name",
    viewId: parameters.get("view") ?? undefined,
    publicationState: parameters.get("publicationState") ?? undefined,
    columns: shownColumns(parameters.get("columns")?.split(","))
  };
}

export function updateWorkflowDefinitionBrowseUrl(source: URL, location: WorkflowDefinitionBrowseLocation) {
  const url = new URL(source);
  const query = workflowBrowseQuery(location);
  const values = {
    folderId: query.folderId, unfiled: query.unfiled, state: query.state === "active" ? null : query.state, search: location.search,
    tagFilters: location.tagFilters?.length ? JSON.stringify(location.tagFilters) : null, includeDescendants: query.includeDescendants, favoritesOnly: query.favoritesOnly,
    sort: query.sort === "name" ? null : query.sort, view: location.viewId, publicationState: query.publicationState, columns: location.columns?.join(",")
  };
  for (const [name, value] of Object.entries(values))
    if (value) url.searchParams.set(name, String(value)); else url.searchParams.delete(name);
  return url;
}
