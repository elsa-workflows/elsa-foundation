import { StudioAlert } from "@elsa-workflows/studio-ui";

/** Told up front: otherwise an author only learns this when publishing the finished process is refused. */
export function BpmnNotRunnableNotice() {
  return <StudioAlert tone="info">
    <strong>Elsa 4.0 can't run BPMN processes.</strong> You can draw this process and import or export it as BPMN XML, but publishing and test runs will be refused.
  </StudioAlert>;
}
