import { qualifyStudioBackendPath, requestStudioNavigation, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";

/** How many records a Home list shows. */
export const homePageSize = 8;

/** Opens the workflow list with the dialog that creates a workflow. */
export const createWorkflowPath = "/workflows/definitions?homeAction=create";

export interface HomeWorkflowSummary {
  id: string;
  name: string;
  createdAt?: string;
  lastModifiedAt?: string;
  publicationState?: string;
}

export interface HomeRunSummary {
  id: string;
  name: string;
  status?: string;
  createdAt?: string;
  startedAt?: string;
  completedAt?: string;
}

export interface NeedsAttentionSnapshot {
  runs: HomeRunSummary[];
  /** False on a new installation, where "nothing needs attention" says nothing. */
  hasRuns: boolean;
}

function asArray(value: unknown): unknown[] {
  if (Array.isArray(value)) return value;
  if (value && typeof value === "object" && Array.isArray((value as { items?: unknown[] }).items)) {
    return (value as { items: unknown[] }).items;
  }
  return [];
}

function workflowName(item: Record<string, unknown>) {
  return String(item.name ?? item.displayName ?? item.id ?? "Untitled workflow");
}

function runName(item: Record<string, unknown>, workflowName?: string) {
  return String(item.name ?? item.definitionName ?? workflowName ?? item.workflowExecutionId ?? item.id ?? "Untitled run");
}

function runId(item: Record<string, unknown>) {
  return String(item.workflowExecutionId ?? item.id ?? "");
}

function optionalString(value: unknown) {
  return typeof value === "string" && value.length > 0 ? value : undefined;
}

function toWorkflowSummary(record: Record<string, unknown>): HomeWorkflowSummary {
  return {
    id: String(record.id ?? record.definitionId ?? ""),
    name: workflowName(record),
    createdAt: optionalString(record.createdAt),
    lastModifiedAt: optionalString(record.lastModifiedAt),
    publicationState: optionalString(record.publicationState)
  };
}

function toRunSummary(
  record: Record<string, unknown>,
  definitionNames?: ReadonlyMap<string, string>
): HomeRunSummary {
  const definitionId = optionalString(record.definitionId);
  return {
    id: runId(record),
    name: runName(record, definitionId ? definitionNames?.get(definitionId) : undefined),
    status: optionalString(record.status),
    createdAt: optionalString(record.createdAt),
    startedAt: optionalString(record.startedAt),
    completedAt: optionalString(record.completedAt)
  };
}

function workflowTimestamp(item: HomeWorkflowSummary) {
  const lastModifiedAt = item.lastModifiedAt ? Date.parse(item.lastModifiedAt) : Number.NaN;
  if (Number.isFinite(lastModifiedAt)) return lastModifiedAt;
  const createdAt = item.createdAt ? Date.parse(item.createdAt) : Number.NaN;
  return Number.isFinite(createdAt) ? createdAt : undefined;
}

/** The latest workflows. The API returns every workflow, in no useful order. */
export async function loadRecentWorkflows(api: ElsaStudioModuleApi, signal: AbortSignal): Promise<HomeWorkflowSummary[]> {
  return (await loadWorkflows(api, signal))
    .sort((left, right) => {
      const leftTimestamp = workflowTimestamp(left);
      const rightTimestamp = workflowTimestamp(right);
      if (leftTimestamp === undefined) return rightTimestamp === undefined ? 0 : 1;
      if (rightTimestamp === undefined) return -1;
      return rightTimestamp - leftTimestamp;
    })
    .slice(0, homePageSize);
}

async function loadWorkflows(api: ElsaStudioModuleApi, signal: AbortSignal): Promise<HomeWorkflowSummary[]> {
  const payload = await api.backend.http.getJson<unknown>("/design/workflows/definitions", { signal });
  return asArray(payload)
    .filter(item => item && typeof item === "object")
    .map(item => toWorkflowSummary(item as Record<string, unknown>))
    .filter(item => item.id);
}

export async function loadRecentRuns(api: ElsaStudioModuleApi, signal: AbortSignal): Promise<HomeRunSummary[]> {
  return loadRuns(api, signal, `/runtime/workflows/instances/page?take=${homePageSize}`);
}

export async function loadNeedsAttention(api: ElsaStudioModuleApi, signal: AbortSignal): Promise<NeedsAttentionSnapshot> {
  const runs = await loadRuns(api, signal, `/runtime/workflows/instances/page?needsAttention=true&take=${homePageSize}`);
  return { runs, hasRuns: runs.length > 0 || await homeHasRun(api, signal) };
}

async function loadRuns(
  api: ElsaStudioModuleApi,
  signal: AbortSignal,
  path: string
): Promise<HomeRunSummary[]> {
  const payload = await api.backend.http.getJson<unknown>(path, { signal });
  const records = asArray(payload).filter(item => item && typeof item === "object") as Record<string, unknown>[];
  if (!records.length) return [];

  let definitionNames: ReadonlyMap<string, string> = new Map();
  try {
    definitionNames = new Map((await loadWorkflows(api, signal)).map(item => [item.id, item.name]));
  } catch (error) {
    if (isAbortError(error, signal)) throw error;
  }

  return records
    .map(record => toRunSummary(record, definitionNames))
    .filter(item => item.id);
}

function isAbortError(error: unknown, signal: AbortSignal) {
  return signal.aborted || (error !== null && typeof error === "object" && "name" in error && error.name === "AbortError");
}

export async function homeHasWorkflow(api: ElsaStudioModuleApi, signal: AbortSignal) {
  return (await loadWorkflows(api, signal)).length > 0;
}

export async function homeHasRun(api: ElsaStudioModuleApi, signal: AbortSignal) {
  return asArray(await api.backend.http.getJson<unknown>("/runtime/workflows/instances/page?take=1", { signal })).length > 0;
}

export function navigateStudioPath(href: string) {
  if (!requestStudioNavigation(window.location.pathname, href)) return false;
  window.history.pushState(window.history.state, "", qualifyStudioBackendPath(href));
  window.dispatchEvent(new PopStateEvent("popstate"));
  return true;
}

export function runStatusTone(status: string | undefined): "neutral" | "success" | "warning" | "danger" | "info" {
  switch ((status ?? "").trim().toLowerCase()) {
    case "completed":
    case "finished":
      return "success";
    case "faulted":
    case "failed":
      return "danger";
    case "running":
    case "executing":
      return "info";
    case "suspended":
    case "waiting":
      return "warning";
    default:
      return "neutral";
  }
}
