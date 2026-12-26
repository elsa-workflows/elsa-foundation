import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { canonicalizeStateForWire, expandStateFromWire } from "./activityInputWire";
import { scopedVariableSignature, selectedNodeSignature } from "../variables/scopedVariables";
import { normalizeActivityPresentation } from "../activities/activityPresentation";
import type { ActivityCatalogLookup } from "./workflowAdapter";
import type {
  ActivityInputOptionsResponse,
  CreateDefinitionRequest,
  DefinitionListState,
  PromoteDraftResponse,
  ScopedVariableAnalysisResponse,
  ScriptBodyWriteSet,
  WorkflowDefinitionDetails,
  WorkflowDefinitionState,
  WorkflowDefinitionsResponse,
  WorkflowDefinitionVersionDetails,
  WorkflowDraft,
  WorkflowFolder,
  WorkflowFolderDetail,
  WorkflowVersionSummary
} from "./workflowTypes";
import {
  ApiCapabilityUnavailableError,
  capabilityIds,
  clearApiCapabilityCache,
  hasCapabilityLink,
  resolveCapabilityLink
} from "../shared/capabilities";
import type { WorkflowTagFilter } from "../definitions/workflowOrganizationApi";

export interface DefinitionListRequest {
  search: string;
  state?: DefinitionListState;
  page: number;
  pageSize: number;
  /** Name enrichment on legacy hosts can reuse their single full-list response instead of paging it again. */
  includeAllWhenUnpaged?: boolean;
  continuationToken?: string;
  folderId?: string | null;
  unfiled?: boolean;
  includeDescendants?: boolean;
  favoritesOnly?: boolean;
  sort?: "name" | "name-desc" | "modified";
  tagFilters?: WorkflowTagFilter[];
  publicationState?: string | null;
}

type WorkflowDraftResponse = Omit<WorkflowDraft, "validationErrors"> & {
  validationErrors?: WorkflowDraft["validationErrors"] | null;
};

type WorkflowDefinitionDetailsResponse = Omit<WorkflowDefinitionDetails, "draft"> & {
  draft?: WorkflowDraftResponse | null;
};

async function definitionsPath(context: StudioEndpointContext) {
  return resolveCapabilityLink(context, capabilityIds.workflowDesign, "workflow-definitions");
}

function folderPath(context: StudioEndpointContext, relation: string, folderId: string) {
  return resolveCapabilityLink(context, capabilityIds.workflowDesign, relation, { folderId });
}

function foldersPath(context: StudioEndpointContext) {
  return resolveCapabilityLink(context, capabilityIds.workflowDesign, "workflow-folders");
}

async function definitionPagePath(context: StudioEndpointContext) {
  try {
    return await resolveCapabilityLink(context, capabilityIds.workflowDesign, "workflow-definitions-page");
  } catch (error) {
    if (error instanceof ApiCapabilityUnavailableError && error.relation === "workflow-definitions-page") return null;
    throw error;
  }
}

export interface FolderDeletionPreview {
  folder: WorkflowFolder;
  parent: WorkflowFolder | null;
  workflowCount: number;
  deletedWorkflowCount: number;
  childFolderCount: number;
  revision: string;
}

export async function previewWorkflowFolderDeletion(context: StudioEndpointContext, folderId: string) {
  const path = await folderPath(context, "workflow-folder-deletion-preview", folderId);
  return context.http.getJson<FolderDeletionPreview>(path);
}

export async function deleteWorkflowFolder(context: StudioEndpointContext, folderId: string,
  request: { previewRevision: string; deleteWorkflows: boolean; operationKey: string }) {
  const path = await folderPath(context, "workflow-folder-delete", folderId);
  await context.http.postJson<unknown>(path, request);
}

export interface WorkflowFolderPage {
  items: WorkflowFolder[];
  nextContinuationToken: string | null;
}

export async function listWorkflowFolders(context: StudioEndpointContext, request: { parentId?: string | null; continuationToken?: string | null; pageSize?: number } = {}) {
  const root = await foldersPath(context);
  const parameters = new URLSearchParams({ pageSize: String(request.pageSize ?? 100) });
  if (request.parentId) parameters.set("parentId", request.parentId);
  if (request.continuationToken) parameters.set("continuationToken", request.continuationToken);
  const response = await context.http.getJson<{ items?: WorkflowFolder[]; nextContinuationToken?: string | null }>(`${root}?${parameters}`);
  return { items: response.items ?? [], nextContinuationToken: response.nextContinuationToken ?? null };
}

export async function getWorkflowFolder(context: StudioEndpointContext, folderId: string) {
  const root = await foldersPath(context);
  return context.http.getJson<WorkflowFolderDetail>(`${root}/${encodeURIComponent(folderId)}`);
}

export async function createWorkflowFolder(context: StudioEndpointContext, request: { name: string; parentId?: string | null }) {
  const root = await foldersPath(context);
  const response = await context.http.postJson<WorkflowFolder | { folder: WorkflowFolder }>(root, request);
  return "folder" in response ? response.folder : response;
}

export async function renameWorkflowFolder(context: StudioEndpointContext, folderId: string, name: string, revision?: string) {
  const path = await folderPath(context, "workflow-folder-rename", folderId);
  await context.http.postJson<unknown>(path, { name, ...(revision ? { revision } : {}) });
}

export async function moveWorkflowFolder(context: StudioEndpointContext, folderId: string, parentId: string | null, revision?: string) {
  const path = await folderPath(context, "workflow-folder-move", folderId);
  await context.http.postJson<unknown>(path, { parentId, ...(revision ? { revision } : {}) });
}

/** Moves one or more definitions to a persisted folder, or to Unfiled when folderId is null. */
export async function moveWorkflowDefinitions(
  context: StudioEndpointContext,
  request: { definitionIds: string[]; folderId: string | null }
) {
  const path = await resolveCapabilityLink(context, capabilityIds.workflowDesign, "workflow-definition-folder-move");
  await context.http.postJson<unknown>(path, request);
}

export async function listDefinitions(context: StudioEndpointContext, request: DefinitionListRequest, signal?: AbortSignal): Promise<WorkflowDefinitionsResponse> {
  const requestOptions: [options?: { signal: AbortSignal }] = signal ? [{ signal }] : [];
  const parameters = new URLSearchParams({
    state: request.state ?? "active"
  });
  const search = request.search.trim();
  if (search) parameters.set("searchTerm", search);

  // Older paged hosts can ignore unknown query parameters. Never turn an unsupported
  // organization predicate into a broader apparently successful result.
  const needsQueryOptions = Boolean(request.tagFilters?.length || request.includeDescendants || request.favoritesOnly || request.publicationState || (request.sort && request.sort !== "name"));
  if (needsQueryOptions && !await hasCapabilityLink(context, capabilityIds.workflowDesign, "workflow-definitions-query")) {
    throw new ApiCapabilityUnavailableError(capabilityIds.workflowDesign, "workflow-definitions-query");
  }
  if (request.folderId || request.unfiled || request.includeDescendants) await foldersPath(context);
  if (request.tagFilters?.length && !await hasCapabilityLink(context, capabilityIds.workflowDesign, "workflow-tags")) {
    throw new ApiCapabilityUnavailableError(capabilityIds.workflowDesign, "workflow-tags");
  }
  if (request.favoritesOnly && !await hasCapabilityLink(context, capabilityIds.workflowDesign, "workflow-favorites")) {
    throw new ApiCapabilityUnavailableError(capabilityIds.workflowDesign, "workflow-favorites");
  }

  const pagedPath = needsQueryOptions
    ? await resolveCapabilityLink(context, capabilityIds.workflowDesign, "workflow-definitions-query")
    : await definitionPagePath(context);
  if (pagedPath) {
    parameters.set("pageSize", String(request.pageSize));
    if (request.continuationToken) parameters.set("continuationToken", request.continuationToken);
    if (request.folderId) parameters.set("folderId", request.folderId);
    if (request.unfiled) parameters.set("unfiled", "true");
    if (request.includeDescendants) parameters.set("includeDescendants", "true");
    if (request.favoritesOnly) parameters.set("favoritesOnly", "true");
    if (request.sort && request.sort !== "name") parameters.set("sort", request.sort);
    if (request.tagFilters?.length) parameters.set("tagFilters", JSON.stringify(request.tagFilters));
    if (request.publicationState) parameters.set("publicationState", request.publicationState);
    const response = await context.http.getJson<{
      items: WorkflowDefinitionsResponse["definitions"];
      nextContinuationToken?: string | null;
      totalCount?: number;
    }>(`${pagedPath}?${parameters.toString()}`, ...requestOptions);
    return {
      definitions: response.items ?? [],
      page: request.page,
      pageSize: request.pageSize,
      nextContinuationToken: response.nextContinuationToken ?? null,
      ...(typeof response.totalCount === "number" ? { totalCount: response.totalCount } : {}),
      isPaged: true
    } satisfies WorkflowDefinitionsResponse;
  }

  if (request.folderId || request.unfiled || request.includeDescendants || request.favoritesOnly || request.tagFilters?.length || request.publicationState || (request.sort && request.sort !== "name")) {
    throw new ApiCapabilityUnavailableError(capabilityIds.workflowDesign, "workflow-definitions-page");
  }

  const response = await context.http.getJson<{ items: WorkflowDefinitionsResponse["definitions"] }>(
    `${await definitionsPath(context)}?${parameters.toString()}`, ...requestOptions);
  const offset = Math.max(0, request.page - 1) * request.pageSize;
  const definitions = response.items ?? [];
  return {
    definitions: request.includeAllWhenUnpaged ? definitions : definitions.slice(offset, offset + request.pageSize),
    page: request.page,
    pageSize: request.pageSize,
    totalCount: definitions.length
  } satisfies WorkflowDefinitionsResponse;
}

export async function getDefinition(context: StudioEndpointContext, definitionId: string, signal?: AbortSignal) {
  const details = await context.http.getJson<WorkflowDefinitionDetailsResponse>(
    `${await definitionsPath(context)}/${encodeURIComponent(definitionId)}`,
    ...(signal ? [{ signal }] as const : []));
  return normalizeDefinitionDetails(details);
}

export async function createDefinition(context: StudioEndpointContext, request: CreateDefinitionRequest) {
  if (request.folderId != null) await foldersPath(context);
  const wireRequest = request.initialState
    ? { ...request, initialState: canonicalizeStateForWire(request.initialState) }
    : request;
  const details = await context.http.postJson<WorkflowDefinitionDetailsResponse>(await definitionsPath(context), wireRequest);
  return normalizeDefinitionDetails(details);
}

export async function deleteDefinition(context: StudioEndpointContext, definitionId: string) {
  await context.http.deleteJson<unknown>(`${await definitionsPath(context)}/${encodeURIComponent(definitionId)}`);
}

export async function restoreDefinition(context: StudioEndpointContext, definitionId: string) {
  await context.http.postJson<unknown>(`${await definitionsPath(context)}/${encodeURIComponent(definitionId)}/restore`, {});
}

export async function deleteDefinitionPermanently(context: StudioEndpointContext, definitionId: string) {
  await context.http.deleteJson<unknown>(`${await definitionsPath(context)}/${encodeURIComponent(definitionId)}/permanent`);
}

export async function updateDefinitionMetadata(
  context: StudioEndpointContext,
  definitionId: string,
  patch: { name: string; description?: string | null }
): Promise<WorkflowDefinitionDetails> {
  const details = await context.http.requestJson<WorkflowDefinitionDetailsResponse>(
    `${await definitionsPath(context)}/${encodeURIComponent(definitionId)}`,
    {
      method: "PATCH",
      headers: { "Content-Type": "application/json", Accept: "application/json" },
      body: JSON.stringify(patch)
    }
  );
  return normalizeDefinitionDetails(details);
}

export async function getWorkflowDefinitionVersion(context: StudioEndpointContext, versionId: string) {
  const path = await resolveCapabilityLink(
    context,
    capabilityIds.workflowDesign,
    "workflow-versions",
    { versionId });
  const details = await context.http.getJson<WorkflowDefinitionVersionDetails>(path);
  return {
    ...details,
    state: expandStateFromWire(details.state),
    activityPresentation: normalizeActivityPresentation(details.activityPresentation)
  };
}

const versionRestoreRelation = "workflow-version-restore";

/** Whether the server can restore and delete versions. */
export function supportsWorkflowVersionChanges(context: StudioEndpointContext) {
  return hasCapabilityLink(context, capabilityIds.workflowDesign, versionRestoreRelation);
}

/** Makes the content of an older version the newest version, and the draft. Refused with `draft-has-changes` when that loses work. */
export async function restoreWorkflowVersion(context: StudioEndpointContext, versionId: string, replaceDraftChanges: boolean) {
  const path = await resolveCapabilityLink(context, capabilityIds.workflowDesign, versionRestoreRelation, { versionId });
  return context.http.postJson<WorkflowVersionSummary>(path, { replaceDraftChanges });
}

export async function deleteWorkflowVersion(context: StudioEndpointContext, versionId: string) {
  const path = await resolveCapabilityLink(context, capabilityIds.workflowDesign, "workflow-versions", { versionId });
  await context.http.deleteJson<unknown>(path);
}

export async function updateDraft(context: StudioEndpointContext, draft: WorkflowDraft) {
  const path = await resolveCapabilityLink(
    context,
    capabilityIds.workflowDesign,
    "workflow-drafts",
    { draftId: draft.id });
  const saved = await context.http.putJson<WorkflowDraftResponse>(path, {
    state: canonicalizeStateForWire(draft.state),
    layout: draft.layout,
    activityPresentation: normalizeActivityPresentation(draft.activityPresentation)
  });
  return normalizeWorkflowDraft(saved);
}

export async function getDraft(context: StudioEndpointContext, draftId: string) {
  const path = await resolveCapabilityLink(
    context,
    capabilityIds.workflowDesign,
    "workflow-drafts",
    { draftId });
  const draft = await context.http.getJson<WorkflowDraftResponse>(path);
  return normalizeWorkflowDraft(draft);
}

export async function discardDraft(context: StudioEndpointContext, draftId: string) {
  const path = await resolveCapabilityLink(
    context,
    capabilityIds.workflowDesign,
    "workflow-drafts",
    { draftId });
  await context.http.deleteJson<unknown>(path);
}

export interface PromotionPreflightIssue {
  code: "draft-validation" | "invalid-version" | "not-forward" | "version-conflict";
  message: string;
  path?: string | null;
}

export interface PromotionPreflightAssessment {
  isReady: boolean;
  assignmentMode: "automatic" | "exact";
  requestedVersion?: string | null;
  resolvedVersion?: string | null;
  latestVersion?: string | null;
  /** The version that the saved draft equals. Promoting the draft makes no new one. */
  existingVersionId?: string | null;
  issues: PromotionPreflightIssue[];
}

const promotionVersionRelations = {
  preflight: "workflow-draft-promote-version-preflight",
  exact: "workflow-draft-promote-exact-version"
} as const;

export async function getWorkflowPromotionVersionCapabilities(context: StudioEndpointContext) {
  const [preflight, exact] = await Promise.all([
    hasCapabilityLink(context, capabilityIds.workflowDesign, promotionVersionRelations.preflight),
    hasCapabilityLink(context, capabilityIds.workflowDesign, promotionVersionRelations.exact)
  ]);
  return { preflight, exact: preflight && exact };
}

export async function preflightDraftPromotion(
  context: StudioEndpointContext,
  draftId: string,
  requestedVersion?: string
) {
  const path = await resolveCapabilityLink(
    context,
    capabilityIds.workflowDesign,
    promotionVersionRelations.preflight,
    { draftId });
  return context.http.postJson<PromotionPreflightAssessment>(
    path,
    requestedVersion === undefined ? {} : { requestedVersion });
}

export async function promoteDraft(
  context: StudioEndpointContext,
  draftId: string,
  requestedVersion?: string,
  operationKey?: string,
  signal?: AbortSignal
) {
  const init = operationKey || signal ? { ...(operationKey ? { retryOnUnauthorized: false } : {}), ...(signal ? { signal } : {}) } : undefined;
  if (requestedVersion !== undefined) {
    const path = await resolveCapabilityLink(
      context,
      capabilityIds.workflowDesign,
      promotionVersionRelations.exact,
      { draftId });
    if (signal?.aborted) throw new DOMException("The draft promotion was aborted.", "AbortError");
    return init
      ? context.http.postJson<PromoteDraftResponse>(path, { requestedVersion, ...(operationKey ? { operationKey } : {}) }, init)
      : context.http.postJson<PromoteDraftResponse>(path, { requestedVersion });
  }
  const draftPath = await resolveCapabilityLink(
    context,
    capabilityIds.workflowDesign,
    "workflow-drafts",
    { draftId });
  if (signal?.aborted) throw new DOMException("The draft promotion was aborted.", "AbortError");
  return init
    ? context.http.postJson<PromoteDraftResponse>(`${draftPath}/promote`, operationKey ? { operationKey } : {}, init)
    : context.http.postJson<PromoteDraftResponse>(`${draftPath}/promote`, {});
}

export async function analyzeScopedVariables(
  context: StudioEndpointContext,
  state: WorkflowDefinitionState,
  nodeId: string,
  signal?: AbortSignal
): Promise<ScopedVariableAnalysisResponse> {
  const path = await resolveCapabilityLink(context, capabilityIds.workflowDesign, "scoped-variable-analysis");
  const response = await context.http.postJson<ScopedVariableAnalysisResponse>(
    path,
    { state: canonicalizeStateForWire(state), nodeId },
    { signal });
  return {
    visibleVariables: Array.isArray(response?.visibleVariables) ? response.visibleVariables : [],
    shadowingWarnings: Array.isArray(response?.shadowingWarnings) ? response.shadowingWarnings : [],
    scriptWrites: readScriptWrites(response?.scriptWrites)
  };
}

// A script body's may-write set (spec 1231 FR-036), or null when the server sent none or an unreadable one.
const readScriptWrites = (value?: ScriptBodyWriteSet | null): ScriptBodyWriteSet | null =>
  value && Array.isArray(value.variables) ? value : null;

export async function getActivityInputOptions(
  context: StudioEndpointContext,
  activityVersionId: string,
  inputName: string,
  nodeId: string,
  workflowState: WorkflowDefinitionState,
  signal: AbortSignal
) {
  const path = await resolveCapabilityLink(
    context,
    capabilityIds.workflowDesign,
    "activity-input-options",
    { activityVersionId, inputName });
  const response = await context.http.postJson<ActivityInputOptionsResponse>(
    path,
    { nodeId, workflowState: canonicalizeStateForWire(workflowState) },
    { signal });
  return Array.isArray(response?.options)
    ? response.options.filter(option =>
      !!option &&
      typeof option.label === "string" && option.label.trim().length > 0 &&
      (typeof option.value === "string" || typeof option.value === "number" || typeof option.value === "boolean"))
    : [];
}

export type ScopedVariableAnalysisStatus = "loading" | "ready" | "unavailable" | "error";

export interface ScopedVariableAnalysis extends ScopedVariableAnalysisResponse {
  status: ScopedVariableAnalysisStatus;
  retry?: () => void;
}

const emptyAnalysis = (status: ScopedVariableAnalysisStatus): ScopedVariableAnalysis =>
  ({ visibleVariables: [], shadowingWarnings: [], scriptWrites: null, status });

export function useScopedVariableAnalysis(
  context: StudioEndpointContext,
  state: WorkflowDefinitionState | null | undefined,
  nodeId: string | null,
  catalog?: ActivityCatalogLookup
): ScopedVariableAnalysis {
  const signature = useMemo(() => scopedVariableSignature(state, catalog), [catalog, state]);
  // A script activity's may-write set follows its own script (spec 1231 FR-036), so the selected node's own state is
  // part of what refetches the analysis.
  const nodeSignature = useMemo(() => selectedNodeSignature(state, nodeId, catalog), [catalog, nodeId, state]);
  const [result, setResult] = useState<ScopedVariableAnalysis>(() => emptyAnalysis("loading"));
  const [retryVersion, setRetryVersion] = useState(0);
  // The node whose script writes the result holds: while another node's analysis loads, its writes are not shown.
  const analyzedNode = useRef<string | null>(null);
  const retry = useCallback(() => {
    clearApiCapabilityCache();
    setRetryVersion(version => version + 1);
  }, []);

  useEffect(() => {
    let active = true;
    const controller = new AbortController();
    setResult(previous => ({
      ...previous,
      status: "loading",
      scriptWrites: analyzedNode.current === nodeId ? previous.scriptWrites : null
    }));

    if (!state) {
      // Capability discovery still runs so the shell performs one predictable bootstrap.
      resolveCapabilityLink(context, capabilityIds.workflowDesign, "scoped-variable-analysis").then(
        () => { if (active) setResult(emptyAnalysis("unavailable")); },
        error => { if (active) setResult(emptyAnalysis(error instanceof ApiCapabilityUnavailableError ? "unavailable" : "error")); });
      return () => { active = false; controller.abort(); };
    }

    if (nodeId === null) {
      resolveCapabilityLink(context, capabilityIds.workflowDesign, "scoped-variable-analysis").then(
        () => { if (active) setResult(emptyAnalysis("ready")); },
        error => { if (active) setResult(emptyAnalysis(error instanceof ApiCapabilityUnavailableError ? "unavailable" : "error")); });
      return () => { active = false; controller.abort(); };
    }

    analyzeScopedVariables(context, state, nodeId, controller.signal).then(
      data => { if (active) { analyzedNode.current = nodeId; setResult({ ...data, status: "ready" }); } },
      error => { if (active) setResult(previous => ({
        ...previous,
        status: error instanceof ApiCapabilityUnavailableError ? "unavailable" : "error"
      })); });

    return () => { active = false; controller.abort(); };
    // `signature` captures visibility-affecting state; full state would refetch on unrelated edits.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [context, nodeId, retryVersion, signature, nodeSignature]);

  return { ...result, retry };
}

function normalizeDefinitionDetails(details: WorkflowDefinitionDetailsResponse): WorkflowDefinitionDetails {
  return {
    ...details,
    draft: details.draft ? normalizeWorkflowDraft(details.draft) : details.draft
  };
}

function normalizeWorkflowDraft(draft: WorkflowDraftResponse): WorkflowDraft {
  return {
    ...draft,
    state: expandStateFromWire(draft.state),
    activityPresentation: normalizeActivityPresentation(draft.activityPresentation),
    validationErrors: Array.isArray(draft.validationErrors) ? draft.validationErrors : []
  };
}
