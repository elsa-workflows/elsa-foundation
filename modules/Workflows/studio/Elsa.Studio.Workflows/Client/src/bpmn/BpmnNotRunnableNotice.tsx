import { StudioAlert } from "@elsa-workflows/studio-ui";

/** Told up front: otherwise an author only learns this when publishing the finished work is refused. */
export function BpmnNotRunnableNotice({ resource }: { resource: "workflow" | "activity" }) {
  return <div className="wf-bpmn-notice"><StudioAlert tone="info">
    <strong>Elsa 4.0 can't run BPMN processes.</strong> You can import and export this one as BPMN XML, but {resource === "workflow"
      ? "publishing and test runs will be refused."
      : "a workflow that uses this activity can't be published or run."}
  </StudioAlert></div>;
}
