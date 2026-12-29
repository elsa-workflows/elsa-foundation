import { Pause, Play, RefreshCw } from "lucide-react";
import type { ExecutionObservationStatus } from "../runs/useExecutionObservation";
import "./runInspectionToolbar.css";

/** Observation changes never issue a workflow command or change the selected occurrence. */
export function RunObservationControls({ following, onFollowingChange, onRefresh, loading = false }: {
  following?: boolean;
  onFollowingChange?(following: boolean): void;
  onRefresh(): void;
  loading?: boolean;
}) {
  return <div className="wf-run-observation-controls" role="group" aria-label="Live updates">
    <button type="button" className="wf-run-tool wf-run-icon-tool" aria-label="Refresh execution" title="Refresh execution"
      disabled={loading} onClick={onRefresh}><RefreshCw size={15} aria-hidden="true" /></button>
    {typeof following === "boolean" && onFollowingChange ? <button type="button" className="wf-run-tool wf-run-live-tool"
      aria-label={following ? "Pause live updates" : "Resume live updates"}
      aria-pressed={following}
      title="Pause or resume recorded updates without changing the inspected occurrence. Pausing updates does not stop the workflow."
      onClick={() => onFollowingChange(!following)}>
      {following ? <Pause size={14} aria-hidden="true" /> : <Play size={14} aria-hidden="true" />}
      <span>{following ? "Live updates" : "Updates paused"}</span>
    </button> : null}
  </div>;
}

export function RunObservationNotice({ status, error }: { status?: ExecutionObservationStatus; error?: string }) {
  const label = status === "paused" ? "Live updates paused · showing last confirmed run data. Pausing updates does not stop the workflow."
    : status === "disconnected" ? "Live updates disconnected · showing last confirmed run data."
    : status === "unavailable" ? "Live updates unavailable."
    : status === "expired" ? "Test Run expired."
    : status === "loading" ? "Connecting to execution…" : "";
  return label || error ? <p className="wf-run-observation-notice" role="status">{label}{error ? ` ${error}` : ""}</p> : null;
}
