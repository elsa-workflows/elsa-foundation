import { useEffect, useRef, useState, type ReactNode } from "react";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioButton } from "@elsa-workflows/studio-ui";
import type { WorkflowInstanceDetails } from "../../workflow-model/workflowTypes";
import { describeUnavailableRetry, readWorkflowParkRecovery, requestActivityRetry, resolveWorkflowParkRecovery, type ActivityRetry } from "./parkRecoveryApi";
import "./runOperationStatus.css";

interface WaitingRetries {
  path: string;
  items: ActivityRetry[];
}

interface ActivityRetriesOptions {
  context: StudioEndpointContext;
  workflowExecutionId: string;
  details: WorkflowInstanceDetails | null;
  /** False while the page has lost its connection. */
  canInteract: boolean;
  refreshVersion: number;
  refresh(): void;
}

interface ActivityRetriesApi {
  /** The activity executions that wait for a retry. */
  activityExecutionIds: ReadonlySet<string>;
  /** Says that failed activities wait, with the button that retries them. */
  status: ReactNode;
  clearFeedback(): void;
}

/** A run can go on while failed activities wait for a retry. It ends only once all of them are retried, so one button retries them all. */
export function useActivityRetries({ context, workflowExecutionId, details, canInteract, refreshVersion, refresh }: ActivityRetriesOptions): ActivityRetriesApi {
  const [waiting, setWaiting] = useState<WaitingRetries | null>(null);
  const [pending, setPending] = useState(false);
  const [retried, setRetried] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [unread, setUnread] = useState(false);
  const attempt = useRef<object | null>(null);
  const button = useRef<HTMLSpanElement | null>(null);
  const message = useRef<HTMLSpanElement | null>(null);
  const running = details?.instance.status === "Running";
  const waits = running && details.instance.needsAttention === true;
  const canManage = details?.instance.canManage !== false;
  const canRetry = waits && canManage && canInteract;
  const incidents = details?.incidents?.map(incident => incident.incidentId).join();

  useEffect(() => {
    attempt.current = null;
    setWaiting(null);
    setUnread(false);
    setPending(false);
    clearFeedback();
  }, [context, workflowExecutionId]);

  useEffect(() => {
    if (!canRetry || pending) return;
    const read = new AbortController();
    void (async () => {
      const path = await resolveWorkflowParkRecovery(context, workflowExecutionId);
      const recovery = path && await readWorkflowParkRecovery(context, path, read.signal);
      if (read.signal.aborted) return;
      setUnread(false);
      setWaiting(path && recovery && recovery.status === "NotParked" ? { path, items: recovery.activityRetries ?? [] } : null);
    })().catch(() => {
      if (read.signal.aborted) return;
      setWaiting(null);
      setUnread(true);
    });
    return () => read.abort();
  }, [context, workflowExecutionId, canRetry, pending, refreshVersion, incidents]);

  function clearFeedback() {
    setRetried(false);
    setFailure(null);
  }

  const items = canRetry && waiting ? waiting.items : [];

  async function retry({ path, items }: WaitingRetries) {
    if (attempt.current) return;
    const current = attempt.current = {};
    setPending(true);
    setFailure(null);
    let started = 0;
    let reason: string | null = null;
    for (const item of items) {
      try {
        await requestActivityRetry(context, path, item.token);
        started++;
      } catch (error) {
        reason = describeFailure(error);
        // Somebody else retried this one. The others can still go.
        if (!(error instanceof StudioHttpError && error.status === 409)) break;
      }
    }
    if (attempt.current !== current) return;
    attempt.current = null;
    // The button goes away with the retries.
    if (button.current?.contains(document.activeElement)) message.current?.focus();
    setWaiting(null);
    setFailure(reason && (started > 0 ? `${started} of ${items.length} retries started. ${reason}` : reason));
    setRetried(!reason);
    setPending(false);
    refresh();
  }

  const error = failure ?? (canRetry && unread ? "The failed activities could not be loaded. Refresh the run to try again." : null);
  const text = error ?? (pending ? "Retrying." : items.length > 0 ? describeWaiting(items.length, retried)
    : retried && details ? describeOutcome(details.instance.status)
    : waits && !canManage ? describeUnavailableRetry(details.instance.runKind) : null);

  return {
    activityExecutionIds: new Set(items.map(item => item.activityExecutionId)),
    status: text ? <div className="wf-operator-status wf-park-recovery" data-tone={error ? "error" : "info"}>
      <span ref={message} role="status" tabIndex={-1}>{text}</span>
      {waiting && items.length > 0 ? <span ref={button}>
        <StudioButton type="button" size="sm" variant="primary" aria-disabled={pending}
          onClick={() => void retry(waiting)}>{items.length > 1 ? `Retry all ${items.length}` : "Retry"}</StudioButton>
      </span> : null}
    </div> : null,
    clearFeedback
  };
}

function describeOutcome(status: string) {
  if (status === "Running") return "Retry started.";
  return status === "Completed" ? "The retry worked. The run is completed." : `The run ended after the retry: ${status}.`;
}

function describeWaiting(count: number, retried: boolean) {
  const waiting = count === 1 ? "1 failed activity waits for a retry" : `${count} failed activities wait for a retry`;
  return retried ? `After the retry, ${waiting}. Check the cause before you try again.` : `${waiting}. Fix the cause first.`;
}

function describeFailure(reason: unknown) {
  if (reason instanceof StudioHttpError) {
    if ([401, 403, 404].includes(reason.status)) return "You can't retry activities of this run.";
    if (reason.status === 409) return "A failed activity was already retried or stopped waiting. Check the run's current state.";
    if (reason.retryAfterSeconds)
      return `The server is busy. Try again in ${reason.retryAfterSeconds} ${reason.retryAfterSeconds === 1 ? "second" : "seconds"}.`;
  }
  return "The retry could not be confirmed. Check the run's current state.";
}
