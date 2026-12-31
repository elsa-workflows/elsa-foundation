import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, hasCapabilityLink, resolveCapabilityLink } from "../../shared/capabilities";
import { isTestRun } from "../../editor/editorHelpers";
import { createRequestId } from "../../shared/requestId";

const recoveryLink = "workflow-instance-recovery";
const runsRetryLink = "workflow-instances-retry";
const retryReason = "Retried from Studio";
/** Few enough for the server to get to most of them in the time that it takes for one request. */
const runsPerRequest = 25;
const triesPerRequest = 3;
const pauseBetweenTries = 1000;

export type WorkflowParkRecovery =
  | { status: "Available"; parkedAt: string; token: string; canRetry?: boolean; canResume?: boolean }
  | { status: "Unavailable"; parkedAt: string }
  | { status: "NotParked"; activityRetries?: ActivityRetry[] };

/** A failed activity of a running run that waits for somebody to retry it. */
export interface ActivityRetry {
  activityExecutionId: string;
  token: string;
}

export async function resolveWorkflowParkRecovery(context: StudioEndpointContext, workflowExecutionId: string) {
  return await hasCapabilityLink(context, capabilityIds.runtime, recoveryLink)
    ? resolveCapabilityLink(context, capabilityIds.runtime, recoveryLink, { workflowExecutionId })
    : null;
}

export async function readWorkflowParkRecovery(context: StudioEndpointContext, path: string, signal: AbortSignal) {
  try {
    return await context.http.getJson<WorkflowParkRecovery>(path, { signal });
  } catch (error) {
    if (error instanceof StudioHttpError && [401, 403, 404].includes(error.status)) return null;
    throw error;
  }
}

export type ParkRecoveryMode = "Retry" | "Resume";

export async function requestWorkflowParkRecovery(context: StudioEndpointContext, path: string, token: string,
  mode: ParkRecoveryMode, signal: AbortSignal) {
  // A legacy server must never interpret Retry as its token-only Resume command.
  const body = mode === "Retry" ? { mode, retryToken: token } : { mode, token };
  await context.http.postJson(path, body, { signal });
}

export async function requestActivityRetry(context: StudioEndpointContext, path: string, token: string) {
  await context.http.postJson(path, { token, operationId: createRequestId(), reason: retryReason });
}

/** What happened to a run whose failed activities had to be retried. No answer came for "Unknown", so it may have been retried. */
export type RunRetryStatus = "Requested" | "NothingToRetry" | "NotFound" | "Busy" | "Failed" | "Unknown";

export function supportsRetryOfRuns(context: StudioEndpointContext) {
  return hasCapabilityLink(context, capabilityIds.runtime, runsRetryLink);
}

/**
 * Retries all failed activities that wait for it in these runs. The answer doesn't wait for the runs. A failure ends it:
 * the runs without a status were not sent.
 */
export async function requestRetryOfRuns(context: StudioEndpointContext, workflowExecutionIds: string[]) {
  const statuses = new Map<string, RunRetryStatus>();
  try {
    const path = await resolveCapabilityLink(context, capabilityIds.runtime, runsRetryLink);
    // The server never retries an activity twice for the same operation, so asking again is safe.
    const operationId = createRequestId();
    for (let start = 0; start < workflowExecutionIds.length; start += runsPerRequest)
      await requestRetryOfSomeRuns(context, path, workflowExecutionIds.slice(start, start + runsPerRequest), operationId, statuses);
    return { statuses };
  } catch (error) {
    return { statuses, failure: error instanceof Error ? error.message : String(error) };
  }
}

async function requestRetryOfSomeRuns(context: StudioEndpointContext, path: string, workflowExecutionIds: string[], operationId: string,
  statuses: Map<string, RunRetryStatus>) {
  let left = workflowExecutionIds;
  for (let tries = 1; left.length > 0; tries++) {
    try {
      const runs = await context.http.postJson<{ workflowExecutionId: string; status: RunRetryStatus }[]>(path,
        { workflowExecutionIds: left, operationId, reason: retryReason });
      for (const { workflowExecutionId, status } of runs) {
        // An earlier try without an answer may have been the one that retried it.
        if (status !== "NothingToRetry" || statuses.get(workflowExecutionId) !== "Unknown") statuses.set(workflowExecutionId, status);
      }
      left = left.filter(id => statuses.get(id) === "Busy");
      if (tries === triesPerRequest) return;
    } catch (error) {
      if (error instanceof StudioHttpError && error.status >= 400 && error.status < 500) throw error;
      left.forEach(id => statuses.set(id, "Unknown"));
      if (tries === triesPerRequest) throw error;
    }
    if (left.length > 0) await new Promise(resolve => setTimeout(resolve, pauseBetweenTries));
  }
}

/** Says why this user gets no way to retry a failed activity that waits for it. */
export function describeUnavailableRetry(runKind?: string | null) {
  return isTestRun(runKind)
    ? "A failed activity waits for a retry, but a test run can't be retried. Stop it, or let it expire."
    : "A failed activity waits for a retry by somebody who can manage this run.";
}
