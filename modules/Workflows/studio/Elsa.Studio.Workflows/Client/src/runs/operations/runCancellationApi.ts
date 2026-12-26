import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, hasCapabilityLink, resolveCapabilityLink } from "../../shared/capabilities";

export interface CancelWorkflowInstanceResponse {
  workflowExecutionId: string;
  status: "Cancelled";
}

const cancellationLink = "workflow-instance-cancel";

/** Only a run that has not ended can be cancelled: Running, or Suspended by an operator. */
export function isCancellableWorkflowStatus(status: string | null | undefined) {
  return status === "Running" || status === "Suspended";
}

export function supportsWorkflowInstanceCancellation(context: StudioEndpointContext) {
  return hasCapabilityLink(context, capabilityIds.runtime, cancellationLink);
}

export async function cancelWorkflowInstance(context: StudioEndpointContext, workflowExecutionId: string, signal?: AbortSignal) {
  const path = await resolveCapabilityLink(context, capabilityIds.runtime, cancellationLink, { workflowExecutionId });

  try {
    const response = await context.http.postJson<CancelWorkflowInstanceResponse>(path, {}, signal ? { signal } : undefined);
    if (response?.workflowExecutionId !== workflowExecutionId || response.status !== "Cancelled") {
      throw new Error("Runtime returned an invalid workflow run cancellation response.");
    }
    return response;
  } catch (error) {
    const status = httpStatus(error);
    // As for deletion, a 404 can also mean resource authorization denied the cancellation.
    if (status === 404) throw new WorkflowRunCancellationRefused("The run is unavailable or you do not have permission to cancel it. Refresh to check its status.");
    if (status !== undefined && status >= 400 && status < 500) throw new WorkflowRunCancellationRefused(error instanceof Error ? error.message : String(error));
    throw error;
  }
}

/** The server answered that it did not cancel the run. Any other failure leaves the outcome unknown. */
export class WorkflowRunCancellationRefused extends Error {
  override name = "WorkflowRunCancellationRefused";
}

function httpStatus(error: unknown) {
  if (typeof error !== "object" || error === null || !("status" in error)) return undefined;
  return typeof error.status === "number" ? error.status : undefined;
}
