import { useCallback, useEffect, useRef, useState } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { cancelWorkflowInstance, supportsWorkflowInstanceCancellation, WorkflowRunCancellationRefused } from "./runCancellationApi";
import { getDialogs } from "../../shared/dialogs";

export interface RunCancellationFeedback {
  workflowExecutionId: string;
  tone: "info" | "error";
  text: string;
}

/**
 * How a cancellation ended: Runtime reported the run Cancelled; Runtime refused it or its outcome could not be confirmed
 * ("failed", and the run is refreshed); the user kept the run (or another cancellation was already open); or the endpoint
 * changed first and the result was dropped.
 */
export type RunCancellationOutcome = "cancelled" | "failed" | "declined" | "stale";

export interface RunCancellation {
  /** The host advertises Cancel for workflow runs. */
  supported: boolean;
  /** The run whose confirmed cancellation is being sent, if any. */
  pending: string | null;
  /** The outcome of the last cancellation on this endpoint. */
  feedback: RunCancellationFeedback | null;
  /** Confirms, then cancels the run. */
  cancel(workflowExecutionId: string): Promise<RunCancellationOutcome>;
  clearFeedback(): void;
}

export function confirmRunCancellation(workflowExecutionId: string) {
  return getDialogs().confirm({
    title: `Cancel workflow run ${workflowExecutionId}?`,
    message: "The run stops now and is marked Cancelled. Activities that have not finished will not run. This cannot be undone.",
    confirmLabel: "Cancel run",
    cancelLabel: "Keep running",
    tone: "danger"
  });
}

/** Cancel for workflow runs on one endpoint: one cancellation at a time, and no result applied after the endpoint changes. */
export function useRunCancellation(context: StudioEndpointContext): RunCancellation {
  const [support, setSupport] = useState<{ context: StudioEndpointContext; supported: boolean } | null>(null);
  const [pending, setPending] = useState<{ context: StudioEndpointContext; workflowExecutionId: string } | null>(null);
  const [feedback, setFeedback] = useState<{ context: StudioEndpointContext; value: RunCancellationFeedback } | null>(null);
  const operation = useRef<{ id: number; controller: AbortController } | null>(null);
  const sequence = useRef(0);
  const currentContext = useRef(context);
  currentContext.current = context;

  useEffect(() => {
    let active = true;
    supportsWorkflowInstanceCancellation(context).then(
      supported => { if (active) setSupport({ context, supported }); },
      () => { if (active) setSupport({ context, supported: false }); });
    return () => {
      active = false;
      sequence.current += 1;
      operation.current?.controller.abort();
      operation.current = null;
      // A hidden workspace tab runs this cleanup but keeps state, so release the pending run too, or Cancel and Delete
      // would stay disabled when the tab comes back.
      setPending(null);
    };
  }, [context]);

  const cancel = useCallback(async (workflowExecutionId: string): Promise<RunCancellationOutcome> => {
    // The confirmation counts as the open operation, so a second Cancel cannot open another dialog behind it.
    if (operation.current) return "declined";
    const operationContext = context;
    const id = ++sequence.current;
    const controller = new AbortController();
    operation.current = { id, controller };
    const isCurrent = () => sequence.current === id && currentContext.current === operationContext;
    const report = (tone: RunCancellationFeedback["tone"], text: string) =>
      setFeedback({ context: operationContext, value: { workflowExecutionId, tone, text } });
    try {
      const confirmed = await confirmRunCancellation(workflowExecutionId);
      if (!isCurrent()) return "stale";
      if (!confirmed) return "declined";
      setPending({ context: operationContext, workflowExecutionId });
      setFeedback(null);
      try {
        await cancelWorkflowInstance(operationContext, workflowExecutionId, controller.signal);
      } catch (error) {
        if (!isCurrent()) return "stale";
        const reason = error instanceof Error ? error.message : String(error);
        // Only a refusal means the run was not cancelled; a lost response or server error may follow a committed cancel.
        report("error", error instanceof WorkflowRunCancellationRefused
          ? `Workflow run ${workflowExecutionId} was not cancelled. ${reason}`
          : `Studio could not confirm that workflow run ${workflowExecutionId} was cancelled. ${reason}`);
        return "failed";
      }
      if (!isCurrent()) return "stale";
      report("info", `Workflow run ${workflowExecutionId} was cancelled.`);
      return "cancelled";
    } finally {
      if (operation.current?.id === id) {
        operation.current = null;
        setPending(null);
      }
    }
  }, [context]);

  const clearFeedback = useCallback(() => setFeedback(null), []);

  return {
    supported: support?.context === context && support.supported,
    pending: pending?.context === context ? pending.workflowExecutionId : null,
    feedback: feedback?.context === context ? feedback.value : null,
    cancel,
    clearFeedback
  };
}
