import { qualifyStudioBackendPath } from "@elsa-workflows/studio-sdk";

const listPath = "/workflows/tags";
const withSearch = (path: string, search: string) => search ? `${path}?${new URLSearchParams({ search })}` : path;

/** The search of the tag list. The address of a tag has it too, so that its breadcrumb returns to the same list. */
export const readTagSearch = (addressQuery: string) => new URLSearchParams(addressQuery).get("search") ?? "";

export const workflowTagsPath = (search = "") => withSearch(listPath, search);
export const newWorkflowTagPath = (search: string) => withSearch(`${listPath}/new`, search);
export const workflowTagPath = (id: string, search = "") => withSearch(`${listPath}/${encodeURIComponent(id)}`, search);

/** Keeps the search in its history entry, so that browser Back returns to the same list. */
export function replaceTagSearch(search: string) {
  window.history.replaceState(window.history.state, "", qualifyStudioBackendPath(workflowTagsPath(search)));
}
