import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, hasCapabilityLink, resolveCapabilityLink } from "../../shared/capabilities";
import { createRequestId } from "../../shared/requestId";

const recoveryLink = "workflow-instance-recovery";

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
  await context.http.postJson(path, { token, operationId: createRequestId(), reason: "Retried from Studio" });
}
