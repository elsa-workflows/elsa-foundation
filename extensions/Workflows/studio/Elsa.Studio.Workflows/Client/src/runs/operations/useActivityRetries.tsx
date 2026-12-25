import { useEffect, useRef, useState, type ReactNode } from "react";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioButton } from "@elsa-workflows/studio-ui";
import type { WorkflowInstanceDetails } from "../../workflow-model/workflowTypes";
import { readWorkflowParkRecovery, requestActivityRetry, resolveWorkflowParkRecovery, type ActivityRetry } from "./parkRecoveryApi";
import "./runOperationStatus.css";

interface WaitingRetries {
  path: string;
  items: ActivityRetry[];
}

interface ActivityRetriesOptions {
  context: StudioEndpointContext;
  workflowExecutionId: string;
  details: WorkflowInstanceDetails | null;
  canManage: boolean;
  refreshVersion: number;
  refreshRun: () => Promise<unknown>;
}

interface ActivityRetriesApi {
  /** The incidents whose activity waits for a retry. */
  incidentIds: ReadonlySet<string>;
  /** Says that failed activities wait, with the button that retries them. */
  status: ReactNode;
}

/** A run can go on while failed activities wait for a retry. It ends only once all of them are retried, so one button retries them all. */
export function useActivityRetries({ context, workflowExecutionId, details, canManage, refreshVersion, refreshRun }: ActivityRetriesOptions): ActivityRetriesApi {
  const [waiting, setWaiting] = useState<WaitingRetries | null>(null);
  const [pending, setPending] = useState(false);
  const [retried, setRetried] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const attempt = useRef<object | null>(null);
  const button = useRef<HTMLSpanElement | null>(null);
  const message = useRef<HTMLSpanElement | null>(null);
  const waits = details?.instance.status === "Running" && details.instance.needsAttention === true;
  const incidents = details?.incidents?.map(incident => incident.incidentId).join();

  useEffect(() => {
    attempt.current = null;
    setWaiting(null);
    setPending(false);
  }, [context, workflowExecutionId]);

  useEffect(() => {
    setRetried(false);
    setError(null);
  }, [context, workflowExecutionId, refreshVersion]);

  useEffect(() => {
    if (!waits || !canManage || pending) return;
    const read = new AbortController();
    void (async () => {
      const path = await resolveWorkflowParkRecovery(context, workflowExecutionId);
      const recovery = path && await readWorkflowParkRecovery(context, path, read.signal);
      if (read.signal.aborted) return;
      setWaiting(path && recovery && recovery.status === "NotParked" ? { path, items: recovery.activityRetries ?? [] } : null);
    })().catch(() => {
      if (read.signal.aborted) return;
      setWaiting(null);
      setError("The failed activities could not be loaded. Refresh the run to try again.");
    });
    return () => read.abort();
  }, [context, workflowExecutionId, waits, canManage, pending, refreshVersion, incidents]);

  const items = waits && canManage && waiting ? waiting.items : [];

  async function retry({ path, items }: WaitingRetries) {
    if (attempt.current) return;
    const current = attempt.current = {};
    setPending(true);
    setError(null);
    let failure: string | null = null;
    try {
      for (const item of items) await requestActivityRetry(context, path, item.token);
    } catch (reason) {
      failure = describeFailure(reason);
    }
    await refreshRun();
    if (attempt.current !== current) return;
    attempt.current = null;
    // The button goes away with the retries.
    if (button.current?.contains(document.activeElement)) message.current?.focus();
    setWaiting(null);
    setError(failure);
    setRetried(!failure);
    setPending(false);
  }

  const text = error ?? (pending ? "Retrying." : items.length > 0 ? describeWaiting(items.length, retried)
    : retried ? "Retry started."
    : waits && !canManage ? "A failed activity waits for a retry by somebody who can manage this run." : null);

  return {
    incidentIds: new Set(items.map(item => item.incidentId)),
    status: text ? <div className="wf-operator-status wf-park-recovery" data-tone={error ? "error" : "info"}>
      <span ref={message} role="status" tabIndex={-1}>{text}</span>
      {waiting && items.length > 0 ? <span ref={button}>
        <StudioButton type="button" size="sm" variant="primary" aria-disabled={pending}
          onClick={() => void retry(waiting)}>{items.length > 1 ? `Retry all ${items.length}` : "Retry"}</StudioButton>
      </span> : null}
    </div> : null
  };
}

function describeWaiting(count: number, retried: boolean) {
  const waiting = count === 1 ? "1 failed activity waits for a retry" : `${count} failed activities wait for a retry`;
  return retried ? `After the retry, ${waiting}. Check the cause before you try again.` : `${waiting}. Fix the cause first.`;
}

function describeFailure(reason: unknown) {
  if (reason instanceof StudioHttpError) {
    if ([401, 403, 404].includes(reason.status)) return "You can't retry activities of this run.";
    if (reason.status === 409) return "The run changed before the retry. Check its current state.";
    if (reason.retryAfterSeconds)
      return `The server is busy. Try again in ${reason.retryAfterSeconds} ${reason.retryAfterSeconds === 1 ? "second" : "seconds"}.`;
  }
  return "The retry could not be confirmed. Check the run's current state.";
}
