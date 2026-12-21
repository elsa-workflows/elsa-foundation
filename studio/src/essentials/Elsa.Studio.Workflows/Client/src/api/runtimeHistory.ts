import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ApiCapabilityUnavailableError, capabilityIds, hasCapabilityLink, invalidateApiCapabilityCache, resolveCapabilityLink } from "./capabilities";
import type { RuntimeHistoryBookmark, RuntimeHistoryBookmarkDetails, RuntimeHistoryBookmarkPage, RuntimeHistoryBookmarkRequest,
  RuntimeHistoryCoverage, RuntimeHistoryEvent, RuntimeHistoryEventDetails, RuntimeHistoryPage, RuntimeHistoryRequest } from "../runtimeHistoryTypes";

export class RuntimeHistoryIdentityError extends Error {}

export interface HistoryEventPageSource {
  event: RuntimeHistoryEvent;
  request: Readonly<RuntimeHistoryRequest>;
  isCurrent(): boolean;
}

export type InspectedHistoryEvent = RuntimeHistoryEventDetails & {
  pageScope?: Pick<RuntimeHistoryPage, "scopeComplete" | "scopeLimitation">;
};

const immutableEventFields = ["historyEventId", "workflowExecutionId", "sequence", "schemaVersion", "name", "category", "authority", "occurredAt", "occurredAtKnown", "activityAncestryKnown", "recordedAt",
  "activityExecutionId", "executableNodeId", "checkpointId", "checkpointOrdinal", "physicalCommitId", "bookmarkId", "incidentId", "attemptId",
  "parentActivityExecutionId", "executionScopeId", "iterationId"] as const;
function immutableEventContent(event: RuntimeHistoryEvent) {
  return JSON.stringify([immutableEventFields.map(key => event[key] ?? null),
    ["historyEventId", "workflowExecutionId", "deliveryId", "commandId", "schedulerWorkItemId"].map(key => event.causation?.[key as keyof NonNullable<RuntimeHistoryEvent["causation"]>] ?? null),
    Object.entries(event.metadata ?? {}).sort(([left], [right]) => left < right ? -1 : left > right ? 1 : 0)]);
}

export function assertUnchangedEvent(previous: RuntimeHistoryEvent, incoming: RuntimeHistoryEvent) {
  if (previous.sequence !== incoming.sequence) throw new RuntimeHistoryIdentityError("A history event changed its recorded position.");
  if (immutableEventContent(previous) !== immutableEventContent(incoming)) throw new RuntimeHistoryIdentityError("An immutable history event changed its recorded content.");
}

export function supportsWorkflowHistory(context: StudioEndpointContext) {
  return hasCapabilityLink(context, capabilityIds.runtime, "workflow-history-page");
}

export class RuntimeHistoryStreamError extends Error {
  constructor(readonly status: number) { super(`The committed history stream returned ${status}.`); }
}

function queryString(request: RuntimeHistoryRequest | RuntimeHistoryBookmarkRequest) {
  const parameters = new URLSearchParams({ limit: String(request.limit ?? 100) });
  for (const [key, value] of Object.entries(request)) {
    if (value !== undefined && value !== null && value !== "") parameters.set(key === "continuationToken" ? "cursor" : key, String(value));
  }
  return parameters;
}

export function validateHistoryEvent(event: RuntimeHistoryEvent, run: string, expectedId?: string) {
  if (!event || event.workflowExecutionId !== run || !event.historyEventId || expectedId && event.historyEventId !== expectedId
    || !Number.isSafeInteger(event.sequence) || event.sequence < 1) {
    throw new RuntimeHistoryIdentityError("History identity did not match this run or event.");
  }
}

export async function getWorkflowHistoryPage(context: StudioEndpointContext, workflowExecutionId: string,
  request: RuntimeHistoryRequest = {}, signal?: AbortSignal): Promise<RuntimeHistoryPage> {
  return readHistoryPage(context, workflowExecutionId, request, { signal });
}

async function readHistoryPage(context: StudioEndpointContext, workflowExecutionId: string,
  request: Readonly<RuntimeHistoryRequest>, options: Pick<RequestInit, "signal" | "cache">): Promise<RuntimeHistoryPage> {
  const path = await resolveCapabilityLink(context, capabilityIds.runtime, "workflow-history-page", { workflowExecutionId });
  options.signal?.throwIfAborted();
  const page = await context.http.getJson<RuntimeHistoryPage>(`${path}?${queryString(request)}`, options);
  return validateHistoryPage(page, workflowExecutionId, request);
}

export async function* getWorkflowHistoryStream(context: StudioEndpointContext, workflowExecutionId: string,
  request: RuntimeHistoryRequest, signal: AbortSignal): AsyncGenerator<RuntimeHistoryPage> {
  // The host releases each stream after 30 seconds. Bound the entire body too, including a broken proxy after headers.
  const controller = new AbortController();
  const forwardAbort = () => controller.abort(signal.reason);
  signal.addEventListener("abort", forwardAbort, { once: true });
  if (signal.aborted) forwardAbort();
  const timeout = globalThis.setTimeout(() => controller.abort(new DOMException("The committed history stream timed out.", "TimeoutError")), 35_000);
  const streamSignal = controller.signal;
  let reader: ReadableStreamDefaultReader<string> | undefined;
  try {
    let path: string;
    try {
      path = await awaitHistoryStream(streamSignal,
        () => resolveCapabilityLink(context, capabilityIds.runtime, "workflow-history-live", { workflowExecutionId }));
    } catch (error) {
      if (streamSignal.aborted && !signal.aborted) invalidateApiCapabilityCache(context);
      if (error instanceof ApiCapabilityUnavailableError) throw new RuntimeHistoryStreamError(501);
      throw error;
    }
    const response = await awaitHistoryStream(streamSignal, () => context.http.requestResponse!(`${path}?${queryString(request)}`, {
      headers: { Accept: "application/x-ndjson" }, cache: "no-store", signal: streamSignal
    }), lateResponse => { void lateResponse.body?.cancel().catch(() => undefined); });
    if (!response.ok) throw new RuntimeHistoryStreamError(response.status);
    if (response.headers.get("content-type")?.split(";")[0] !== "application/x-ndjson" || !response.body)
      throw new RuntimeHistoryIdentityError("The committed history stream has an unexpected response type.");

    reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    let buffer = "";
    while (true) {
      const chunk = await awaitHistoryStream(streamSignal, () => reader!.read());
      if (chunk.done) break;
      buffer += chunk.value;
      for (let newline = buffer.indexOf("\n"); newline >= 0; newline = buffer.indexOf("\n")) {
        streamSignal.throwIfAborted();
        const line = buffer.slice(0, newline);
        buffer = buffer.slice(newline + 1);
        let frame: { page?: RuntimeHistoryPage; status?: number };
        try { frame = JSON.parse(line); }
        catch { throw new RuntimeHistoryIdentityError("A committed history frame could not be read."); }
        if (frame?.status) throw new RuntimeHistoryStreamError(frame.status);
        if (!frame?.page) throw new RuntimeHistoryIdentityError("A committed history frame has no page.");
        yield validateHistoryPage(frame.page, workflowExecutionId, request);
      }
    }
    if (buffer.length) throw new Error("The committed history stream ended partway through a page.");
  } finally {
    globalThis.clearTimeout(timeout);
    signal.removeEventListener("abort", forwardAbort);
    if (reader) {
      void reader.cancel().catch(() => undefined);
      reader.releaseLock();
    }
  }
}

function awaitHistoryStream<T>(signal: AbortSignal, operation: () => Promise<T>, discard?: (value: T) => void): Promise<T> {
  return new Promise((resolve, reject) => {
    const abort = () => reject(signal.reason);
    signal.addEventListener("abort", abort, { once: true });
    if (signal.aborted) abort();
    // Some authenticated transports wait for token acquisition before passing the signal to fetch.
    void Promise.resolve().then(() => { signal.throwIfAborted(); return operation(); }).then(value => {
      signal.removeEventListener("abort", abort);
      if (signal.aborted) discard?.(value);
      else resolve(value);
    }, error => {
      signal.removeEventListener("abort", abort);
      reject(error);
    });
  });
}

function validateHistoryPage(page: RuntimeHistoryPage, workflowExecutionId: string, request: RuntimeHistoryRequest) {
  validateHistoryCoverage(page.coverage);
  let previous = 0;
  for (const event of page.items) {
    validateHistoryEvent(event, workflowExecutionId);
    if (event.sequence <= previous || event.sequence > page.upperSequence) throw new RuntimeHistoryIdentityError("History page order was inconsistent.");
    if (request.activityExecutionId && !request.includeDescendants && event.activityExecutionId !== request.activityExecutionId
      || request.bookmarkId && event.bookmarkId !== request.bookmarkId)
      throw new RuntimeHistoryIdentityError("History event did not belong to the requested exact scope.");
    previous = event.sequence;
  }
  return page;
}

export async function getWorkflowHistoryEvent(context: StudioEndpointContext, workflowExecutionId: string,
  historyEventId: string, signal?: AbortSignal, source?: HistoryEventPageSource): Promise<InspectedHistoryEvent> {
  let path: string;
  try {
    path = await resolveCapabilityLink(context, capabilityIds.runtime, "workflow-history-event", { workflowExecutionId, historyEventId });
  } catch (error) {
    // Only an absent relation permits a page read. An advertised exact endpoint owns all of its results.
    if (!source || !(error instanceof ApiCapabilityUnavailableError) || error.capabilityId !== capabilityIds.runtime
      || error.relation !== "workflow-history-event") throw error;
    validateHistoryEvent(source.event, workflowExecutionId, historyEventId);
    if (!source.isCurrent()) throw new RuntimeHistoryIdentityError("This history page is no longer available in the current view.");
    const page = await readHistoryPage(context, workflowExecutionId, source.request, { signal, cache: "no-store" });
    signal?.throwIfAborted();
    if (!source.isCurrent()) throw new RuntimeHistoryIdentityError("This history page is no longer available in the current view.");
    const matches = page.items.filter(item => item.historyEventId === historyEventId || item.sequence === source.event.sequence);
    if (matches.length !== 1 || page.coverage.purgedThroughSequence >= source.event.sequence)
      throw new RuntimeHistoryIdentityError("The source page no longer contains one exact retained event.");
    const [event] = matches;
    assertUnchangedEvent(source.event, event);
    return { event, coverage: page.coverage, readAt: page.readAt,
      pageScope: { scopeComplete: page.scopeComplete, scopeLimitation: page.scopeLimitation } };
  }
  const result = await context.http.getJson<RuntimeHistoryEventDetails>(path, { signal });
  validateHistoryCoverage(result.coverage);
  validateHistoryEvent(result.event, workflowExecutionId, historyEventId);
  return result;
}

export async function listWorkflowHistoryBookmarks(context: StudioEndpointContext, workflowExecutionId: string,
  request: RuntimeHistoryBookmarkRequest = {}, signal?: AbortSignal): Promise<RuntimeHistoryBookmarkPage> {
  const path = await resolveCapabilityLink(context, capabilityIds.runtime, "workflow-history-bookmarks", { workflowExecutionId });
  const result = await context.http.getJson<RuntimeHistoryBookmarkPage>(`${path}?${queryString(request)}`, { signal });
  validateHistoryCoverage(result.coverage);
  for (const item of result.items) {
    validateHistoryBookmark(item, workflowExecutionId);
    if (request.activityExecutionId && !request.includeDescendants && item.bookmark.identity.activityExecutionId !== request.activityExecutionId)
      throw new RuntimeHistoryIdentityError("Bookmark history identity did not match the requested execution.");
  }
  return result;
}

export async function getWorkflowHistoryBookmark(context: StudioEndpointContext, workflowExecutionId: string,
  bookmarkId: string, signal?: AbortSignal): Promise<RuntimeHistoryBookmarkDetails> {
  const path = await resolveCapabilityLink(context, capabilityIds.runtime, "workflow-history-bookmark", { workflowExecutionId, bookmarkId });
  const result = await context.http.getJson<RuntimeHistoryBookmarkDetails>(path, { signal });
  validateHistoryCoverage(result.coverage);
  validateHistoryBookmark(result.bookmark, workflowExecutionId, bookmarkId);
  return result;
}

function validateHistoryBookmark(item: RuntimeHistoryBookmark, run: string, expectedId?: string) {
  const identity = item?.bookmark?.identity;
  if (!identity || identity.workflowExecutionId !== run || !identity.activityExecutionId || !identity.bookmarkId
    || expectedId && identity.bookmarkId !== expectedId)
    throw new RuntimeHistoryIdentityError("Bookmark history identity did not match this run or handle.");
}

function validateHistoryCoverage(coverage: RuntimeHistoryCoverage) {
  if (coverage.state === "invalid")
    throw new RuntimeHistoryIdentityError("History integrity could not be established. Refresh after repair.");
}
