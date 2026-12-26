import { afterEach, describe, expect, it, vi } from "vitest";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { clearApiCapabilityCache } from "../../../shared/capabilities";
import { StudioHttpError } from "@elsa-workflows/studio-sdk";
import { cancelWorkflowInstance, isCancellableWorkflowStatus, supportsWorkflowInstanceCancellation, WorkflowRunCancellationRefused } from "../runCancellationApi";

afterEach(clearApiCapabilityCache);

describe("workflow run cancellation client", () => {
  it("posts to the advertised templated relation and validates the response", async () => {
    const postJson = vi.fn(async () => ({ workflowExecutionId: "run/1", status: "Cancelled" }));
    const client = context(postJson, cancellationCapabilities);

    await expect(supportsWorkflowInstanceCancellation(client)).resolves.toBe(true);
    await expect(cancelWorkflowInstance(client, "run/1")).resolves.toEqual({ workflowExecutionId: "run/1", status: "Cancelled" });

    expect(postJson).toHaveBeenCalledWith("/runtime/workflows/instances/run%2F1/cancel", {}, undefined);
  });

  it("passes the abort signal through", async () => {
    const postJson = vi.fn(async () => ({ workflowExecutionId: "run-1", status: "Cancelled" }));
    const signal = new AbortController().signal;

    await cancelWorkflowInstance(context(postJson, cancellationCapabilities), "run-1", signal);

    expect(postJson).toHaveBeenCalledWith("/runtime/workflows/instances/run-1/cancel", {}, { signal });
  });

  it("does not claim support or call an endpoint when the host does not advertise Cancel", async () => {
    const postJson = vi.fn(async () => ({ workflowExecutionId: "run-1", status: "Cancelled" }));
    const client = context(postJson, legacyCapabilities);

    await expect(supportsWorkflowInstanceCancellation(client)).resolves.toBe(false);
    await expect(cancelWorkflowInstance(client, "run-1")).rejects.toThrow("workflow-instance-cancel");
    expect(postJson).not.toHaveBeenCalled();
  });

  it("refuses a response for another run or another status", async () => {
    for (const body of [{ workflowExecutionId: "run-2", status: "Cancelled" }, { workflowExecutionId: "run-1", status: "Running" }, null]) {
      clearApiCapabilityCache();
      await expect(cancelWorkflowInstance(context(vi.fn(async () => body), cancellationCapabilities), "run-1"))
        .rejects.toThrow("invalid workflow run cancellation response");
    }
  });

  it("does not claim success for an absent or resource-denied run", async () => {
    const postJson = vi.fn(async () => { throw { status: 404 }; });

    await expect(cancelWorkflowInstance(context(postJson, cancellationCapabilities), "run-1"))
      .rejects.toThrow("The run is unavailable or you do not have permission to cancel it.");
    await expect(cancelWorkflowInstance(context(postJson, cancellationCapabilities), "run-1")).rejects.toBeInstanceOf(WorkflowRunCancellationRefused);
  });

  it("marks only the server's answers as refusals, so a lost or failed request is not reported as not cancelled", async () => {
    const refused = vi.fn(async () => { throw new StudioHttpError(409, "This run has already ended."); });
    const failed = vi.fn(async () => { throw new StudioHttpError(500, "Internal Server Error"); });
    const lost = vi.fn(async () => { throw new TypeError("Failed to fetch"); });
    const unsettled = vi.fn(async () => { throw new StudioHttpError(503, "The cancellation did not settle in time. Refresh the run to check its status, then try again."); });

    await expect(cancelWorkflowInstance(context(refused, cancellationCapabilities), "run-1")).rejects.toBeInstanceOf(WorkflowRunCancellationRefused);
    await expect(cancelWorkflowInstance(context(refused, cancellationCapabilities), "run-1")).rejects.toThrow("This run has already ended.");
    await expect(cancelWorkflowInstance(context(failed, cancellationCapabilities), "run-1")).rejects.not.toBeInstanceOf(WorkflowRunCancellationRefused);
    await expect(cancelWorkflowInstance(context(lost, cancellationCapabilities), "run-1")).rejects.not.toBeInstanceOf(WorkflowRunCancellationRefused);
    // The kernel answers 503 when a Terminate may already have been sent but the run did not settle.
    await expect(cancelWorkflowInstance(context(unsettled, cancellationCapabilities), "run-1")).rejects.not.toBeInstanceOf(WorkflowRunCancellationRefused);
    await expect(cancelWorkflowInstance(context(unsettled, cancellationCapabilities), "run-1")).rejects.toThrow("did not settle in time");
  });

  it("preserves the server's reason for other refusals", async () => {
    const postJson = vi.fn(async () => { throw new Error("This run has already ended. Only running or suspended runs can be cancelled."); });

    await expect(cancelWorkflowInstance(context(postJson, cancellationCapabilities), "run-1"))
      .rejects.toThrow("This run has already ended.");
  });

  it("offers Cancel only for runs that have not ended", () => {
    expect(["Running", "Suspended"].filter(isCancellableWorkflowStatus)).toEqual(["Running", "Suspended"]);
    for (const status of ["Pending", "Completed", "Faulted", "Cancelled", "", null, undefined])
      expect(isCancellableWorkflowStatus(status)).toBe(false);
  });
});

function context(postJson: (url: string, body: unknown, init?: unknown) => Promise<unknown>, capabilities: unknown) {
  const getJson = vi.fn(async () => capabilities);
  return {
    baseUrl: `test://workflow-instance-cancel-${Math.random()}`,
    http: { getJson, postJson: vi.fn(postJson) }
  } as unknown as StudioEndpointContext;
}

const legacyCapabilities = {
  capabilities: [{
    id: "elsa.api.runtime",
    contractVersion: "1",
    links: [{ rel: "workflow-instances", href: "runtime/workflows/instances" }]
  }]
};

const cancellationCapabilities = {
  capabilities: [{
    id: "elsa.api.runtime",
    contractVersion: "1",
    links: [{ rel: "workflow-instance-cancel", href: "runtime/workflows/instances/{workflowExecutionId}/cancel", templated: true }]
  }]
};
