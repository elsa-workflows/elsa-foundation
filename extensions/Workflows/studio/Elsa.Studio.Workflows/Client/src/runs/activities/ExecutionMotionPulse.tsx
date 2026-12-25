import "./executionMotion.css";

export function ExecutionActivityPulse({ pulse, status }: { pulse?: string; status?: string }) {
  return pulse ? <span key={pulse} data-execution-status={status} className="wf-execution-node-pulse" aria-hidden="true" /> : null;
}
