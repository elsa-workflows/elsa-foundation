import { qualifyStudioBackendPath } from "@elsa-workflows/studio-sdk";

const path = "/workflows/instances";
const names = ["needsAttention", "status", "runKind", "definitionId", "workflowExecutionId", "artifactId", "correlationId", "from", "to"] as const;

/** What the Runs list shows, as in its address. An empty value does not filter. */
export type RunListLocation = Record<typeof names[number], string>;

export function readRunListLocation(search: string): RunListLocation {
  const query = new URLSearchParams(search);
  const location = Object.fromEntries(names.map(name => [name, query.get(name) ?? ""])) as RunListLocation;
  return location.needsAttention === "true" ? location : { ...location, needsAttention: "" };
}

export function runListPath(location: RunListLocation) {
  const query = new URLSearchParams(names.filter(name => location[name]).map(name => [name, location[name]]));
  return `${path}${query.size ? `?${query}` : ""}`;
}

/** Accepts only a link to the Runs list itself, so that a crafted link to a run can't lead elsewhere on return. */
export function getRunListBackLocation(returnTo: string | null): string {
  const match = returnTo?.match(/^\/workflows\/instances(\?[^#]*)?$/);
  return runListPath(readRunListLocation(match?.[1] ?? ""));
}

/** Keeps the filters in their history entry, so that browser Back returns to the same list. */
export function replaceRunListLocation(location: RunListLocation) {
  window.history.replaceState(window.history.state, "", qualifyStudioBackendPath(runListPath(location)));
}
