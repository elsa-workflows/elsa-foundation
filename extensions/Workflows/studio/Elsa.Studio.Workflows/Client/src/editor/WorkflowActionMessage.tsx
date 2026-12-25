import { useEffect } from "react";
import "./WorkflowActionMessage.css";

const visibleMs = 8000;

/** Says what the last command did, such as "Copied 1 activity.", above the canvas where the user is looking. */
export function WorkflowActionMessage({ message, onExpired }: { message: string; onExpired(): void }) {
  useEffect(() => {
    if (!message) return;
    const timeout = window.setTimeout(onExpired, visibleMs);
    return () => window.clearTimeout(timeout);
  }, [message, onExpired]);
  return <p className="wf-action-message" role="status">{message}</p>;
}
