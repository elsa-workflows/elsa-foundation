import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, hasCapabilityLink, resolveCapabilityLink } from "../../shared/capabilities";
import { isTestRun } from "../../editor/editorHelpers";
import { createRequestId } from "../../shared/requestId";

const recoveryLink = "workflow-instance-recovery";
const runsRetryLink = "workflow-instances-retry";
const retryReason = "Retried from Studio";
/** Few enough for the server to answer in time. */
const runsPerRequest = 25;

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

export interface RunRetry {
  workflowExecutionId: string;
  status: "Requested" | "NothingToRetry" | "NotFound" | "Busy";
}

export function supportsRetryOfRuns(context: StudioEndpointContext) {
  return hasCapabilityLink(context, capabilityIds.runtime, runsRetryLink);
}

/** Retries all failed activities that wait for it in these runs. The answer doesn't wait for the runs. */
export async function requestRetryOfRuns(context: StudioEndpointContext, workflowExecutionIds: string[], onAnswer: (runs: RunRetry[]) => void) {
  const path = await resolveCapabilityLink(context, capabilityIds.runtime, runsRetryLink);
  const operationId = createRequestId();
  for (let start = 0; start < workflowExecutionIds.length; start += runsPerRequest)
    onAnswer(await context.http.postJson<RunRetry[]>(path,
      { workflowExecutionIds: workflowExecutionIds.slice(start, start + runsPerRequest), operationId, reason: retryReason }));
}

/** Says why this user gets no way to retry a failed activity that waits for it. */
export function describeUnavailableRetry(runKind?: string | null) {
  return isTestRun(runKind)
    ? "A failed activity waits for a retry, but a test run can't be retried. Stop it, or let it expire."
    : "A failed activity waits for a retry by somebody who can manage this run.";
}
