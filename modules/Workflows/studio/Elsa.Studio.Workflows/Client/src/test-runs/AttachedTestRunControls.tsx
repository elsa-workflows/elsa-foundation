import { StudioAlert, StudioButton, StudioLoadingStatus } from "@elsa-workflows/studio-ui";
import { RunObservationControls, RunObservationNotice } from "./RunObservationControls";
import { isTerminalExecution } from "../runs/useExecutionObservation";
import type { EditorRunCanvas } from "./useEditorRunCanvas";

/** Shows or hides the results of a test run on the canvas, and follows them while the run goes on. */
export function AttachedTestRunControls({ canvas, expired = false }: {
  canvas: EditorRunCanvas;
  /** The run data of an expired test run can no longer be read. */
  expired?: boolean;
}) {
  if (expired) return null;
  const complete = canvas.observationStatus === "connected" && isTerminalExecution(canvas.status);
  return <div className="wf-attached-test-run" role="group" aria-label="Execution controls">
    {canvas.eligible ? <>
      <div className="wf-attached-run-actions">
        {/* The page says what a snapshot is and has the way back. */}
        {canvas.snapshotView ? null : canvas.attached
          ? <StudioButton size="sm" onClick={canvas.detach}>Hide results on the canvas</StudioButton>
          : <StudioButton size="sm" onClick={canvas.attach}>{canvas.stale ? "Show the tested version" : "Show results on the canvas"}</StudioButton>}
        {canvas.attached && !complete ? <RunObservationControls following={canvas.following} onFollowingChange={canvas.setFollowing}
          onRefresh={canvas.refresh} loading={canvas.loading} /> : null}
      </div>
      {canvas.loading && !canvas.details ? <StudioLoadingStatus>Loading run data…</StudioLoadingStatus> : null}
      {canvas.attached ? <RunObservationNotice status={canvas.observationStatus} /> : null}
    </> : null}
    {canvas.error ? <StudioAlert tone="danger">{canvas.error} {canvas.attached ? <StudioButton size="sm" onClick={canvas.refresh}>Try again</StudioButton> : null}</StudioAlert> : null}
  </div>;
}
