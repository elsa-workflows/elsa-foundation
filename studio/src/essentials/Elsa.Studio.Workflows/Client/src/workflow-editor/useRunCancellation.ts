import { useCallback, useEffect, useRef, useState } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { cancelWorkflowInstance, supportsWorkflowInstanceCancellation } from "../api/runCancellation";
import { getDialogs } from "./dialogs";

export interface RunCancellationFeedback {
  workflowExecutionId: string;
  tone: "info" | "error";
  text: string;
}

export interface RunCancellation {
  /** The host advertises Cancel for workflow runs. */
  supported: boolean;
  /** The run whose cancellation is being confirmed or sent, if any. */
  pending: string | null;
  /** The outcome of the last cancellation on this endpoint. */
  feedback: RunCancellationFeedback | null;
  /** Confirms, then cancels the run. Resolves true once Runtime reports it Cancelled. */
  cancel(workflowExecutionId: string): Promise<boolean>;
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
    };
  }, [context]);

  const cancel = useCallback(async (workflowExecutionId: string) => {
    if (operation.current) return false;
    const operationContext = context;
    const id = ++sequence.current;
    const controller = new AbortController();
    operation.current = { id, controller };
    const isCurrent = () => sequence.current === id && currentContext.current === operationContext;
    const report = (tone: RunCancellationFeedback["tone"], text: string) =>
      setFeedback({ context: operationContext, value: { workflowExecutionId, tone, text } });
    setPending({ context: operationContext, workflowExecutionId });
    try {
      const confirmed = await confirmRunCancellation(workflowExecutionId);
      if (!confirmed || !isCurrent()) return false;
      setFeedback(null);
      try {
        await cancelWorkflowInstance(operationContext, workflowExecutionId, controller.signal);
      } catch (error) {
        if (isCurrent()) report("error", `Workflow run ${workflowExecutionId} was not cancelled. ${error instanceof Error ? error.message : String(error)}`);
        return false;
      }
      if (!isCurrent()) return false;
      report("info", `Workflow run ${workflowExecutionId} was cancelled.`);
      return true;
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
