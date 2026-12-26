import { StudioAlert, StudioLoadingStatus } from "@elsa-workflows/studio-ui";
import { ArrowLeft, Eye } from "lucide-react";
import { RunObservationControls, RunObservationNotice } from "./RunObservationControls";
import { isTerminalExecution } from "../runs/useExecutionObservation";
import type { EditorRunCanvas } from "./useEditorRunCanvas";
import "./attachedTestRun.css";

export function AttachedTestRunControls({ canvas, expired = false }: {
  canvas: EditorRunCanvas;
  /** The Test Run expired; its run data can no longer be read, so it is not offered for attaching. */
  expired?: boolean;
}) {
  return <div className="wf-attached-test-run" role="group" aria-label="Execution controls">
    {canvas.eligible ? <>
      {/* The page says what a snapshot is and has the way back. */}
      {canvas.snapshotView ? null : <StudioAlert>{canvas.stale ? "The design changed. Run overlays are hidden." : canvas.attached && expired ? "The Test Run expired. Run overlays are hidden." : canvas.attached ? "Execution on this canvas" : "Editing the current draft"}</StudioAlert>}
      <div className="wf-attached-run-actions">
        {canvas.attached ? <>
          {canvas.snapshotView ? null : <button type="button" className="wf-run-tool" onClick={canvas.detach}><ArrowLeft size={14} aria-hidden="true" />Return to editing</button>}
          {/* The summary already says the Test Run expired; there is nothing left to follow or refresh. */}
          {expired ? null : <RunObservationControls following={canvas.following} onFollowingChange={canvas.setFollowing} onRefresh={canvas.refresh}
            loading={canvas.loading} complete={canvas.observationStatus === "connected" && isTerminalExecution(canvas.status)} />}
        </> : expired ? null : <button type="button" className="wf-run-tool" onClick={canvas.attach}><Eye size={14} aria-hidden="true" />{canvas.stale ? "Inspect captured snapshot" : "Show execution"}</button>}
      </div>
      {canvas.loading && !canvas.details ? <StudioLoadingStatus>Loading run data…</StudioLoadingStatus> : null}
      {canvas.repeated ? <span>Some activities ran more than once. Choose an occurrence in Run data.</span> : null}
      {canvas.attached && canvas.granularity === "boundary-level" ? <span>Activity state is recorded at commit boundaries.</span> : null}
      {canvas.attached && !expired ? <RunObservationNotice status={canvas.observationStatus} /> : null}
    </> : null}
    {canvas.error && !expired ? <StudioAlert tone="danger">{canvas.error}</StudioAlert> : null}
  </div>;
}
