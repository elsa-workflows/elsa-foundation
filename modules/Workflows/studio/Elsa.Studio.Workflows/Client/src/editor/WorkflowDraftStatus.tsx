import type { ReactNode } from "react";
import { StatusChip } from "@elsa-workflows/studio-ui";
import { inSlot, type WorkflowPublicationStatus } from "./workflowPublicationStatus";

export function WorkflowDraftStatus({ template }: { template: boolean }) {
  return <StatusChip tone="neutral">{template ? "Template" : "Draft"}</StatusChip>;
}

/** Which version runs now, beside the name of the workflow. */
export function livePublicationLine(status: WorkflowPublicationStatus): ReactNode {
  switch (status.status) {
    case "loading": return undefined;
    case "unavailable": return <span title={status.reason}>Live version unknown</span>;
    case "empty": return "Not published";
    case "active": return status.slots.map(({ slotName, version }) => `${version ? `Version ${version} is live` : "Live"}${inSlot(slotName, status.slots.length)}`).join(", ");
  }
}
