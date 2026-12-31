import React, { Suspense, type ComponentProps } from "react";
import { lazyComponent } from "@elsa-workflows/studio-sdk";

export const WorkflowTestDrivePanel = lazyComponent(() =>
  import("./WorkflowTestDrivePanel").then(module => ({ default: module.WorkflowTestDrivePanel })));

export const WorkflowTestRunControls = lazyComponent(() =>
  import("./WorkflowTestRunControls").then(module => ({ default: module.WorkflowTestRunControls })));

export function LazyWorkflowTestDrivePanel(props: ComponentProps<typeof WorkflowTestDrivePanel>) {
  return (
    <Suspense fallback={
      <div className="wf-test-drive-panel">
        <p className="wf-test-drive-loading" role="status">Loading Test Run setup…</p>
      </div>
    }>
      <WorkflowTestDrivePanel {...props} />
    </Suspense>
  );
}

export function LazyWorkflowTestRunControls(props: ComponentProps<typeof WorkflowTestRunControls>) {
  return (
    <Suspense fallback={
      <section className="wf-test-run-controls" aria-label="Test Run controls">
        <p className="wf-test-drive-loading" role="status">Loading Test Run controls…</p>
      </section>
    }>
      <WorkflowTestRunControls {...props} />
    </Suspense>
  );
}
