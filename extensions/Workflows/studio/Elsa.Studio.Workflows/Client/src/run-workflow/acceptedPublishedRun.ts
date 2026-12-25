import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { runtimeValueContextId } from "../runs/activities/RuntimeValueEvidence";

/** Same first-commit visibility window as isolated draft Test Run (#6223). */
export const initialPublishedRunVisibilityMs = 10_000;

interface AcceptedPublishedRun {
  identity: string;
  deadline: number;
  confirmed: boolean;
}

const acceptedPublishedRuns = new Map<string, AcceptedPublishedRun>();

export function acceptedPublishedRunIdentity(context: StudioEndpointContext, workflowExecutionId: string) {
  return JSON.stringify([runtimeValueContextId(context), workflowExecutionId]);
}

export function rememberAcceptedPublishedRun(context: StudioEndpointContext, workflowExecutionId: string) {
  const id = workflowExecutionId.trim();
  if (!id) return;
  pruneAcceptedPublishedRuns();
  const identity = acceptedPublishedRunIdentity(context, id);
  acceptedPublishedRuns.set(identity, { identity, deadline: Date.now() + initialPublishedRunVisibilityMs, confirmed: false });
}

export function peekAcceptedPublishedRun(context: StudioEndpointContext, workflowExecutionId: string) {
  pruneAcceptedPublishedRuns();
  return acceptedPublishedRuns.get(acceptedPublishedRunIdentity(context, workflowExecutionId)) ?? null;
}

/** True while this exact backend+run is still waiting for its first successful Runtime read. */
export function isPendingAcceptedPublishedRun(context: StudioEndpointContext, workflowExecutionId: string) {
  const pending = peekAcceptedPublishedRun(context, workflowExecutionId);
  return !!pending && !pending.confirmed && Date.now() < pending.deadline;
}

export function confirmAcceptedPublishedRun(context: StudioEndpointContext, workflowExecutionId: string) {
  const pending = acceptedPublishedRuns.get(acceptedPublishedRunIdentity(context, workflowExecutionId));
  if (pending) pending.confirmed = true;
}

export function resetAcceptedPublishedRuns() {
  acceptedPublishedRuns.clear();
}

export function isHttpStatus(error: unknown, status: number) {
  return typeof error === "object" && error !== null && "status" in error && error.status === status;
}

function pruneAcceptedPublishedRuns() {
  const now = Date.now();
  for (const [identity, pending] of acceptedPublishedRuns) {
    if (pending.confirmed || now >= pending.deadline) acceptedPublishedRuns.delete(identity);
  }
}
